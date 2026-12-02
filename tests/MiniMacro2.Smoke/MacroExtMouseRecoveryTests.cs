using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Compiler-to-runtime mouse recovery checks with synthetic callbacks only.
/// No OS input is emitted. Every scenario requires native execution for PASS.</summary>
internal static class MacroExtMouseRecoveryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt successful mouse click needs no recovery release", async () =>
        {
            var trace = new List<string>();
            var result = await Run("click 10, 20\n", Connected(trace));
            Require(result.Status == MacroRunStatus.Completed, "successful click");
            Require(trace.SequenceEqual(new[] { "MOVE:10,20", "MOUSE:left:click" }),
                "no redundant mouse up after successful click");
        });

        await check("MacroExt partially failed mouse click is released during cleanup", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("secret-click-fault");
            };
            var result = await Run("click 1, 2\nlog 'forbidden'\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST",
                "provider error preserved after successful mouse cleanup");
            Require(!result.ErrorMessage.Contains("secret-click-fault"), "host secret redacted");
            Require(trace.SequenceEqual(new[] { "MOVE:1,2", "MOUSE:left:click", "MOUSE:left:up" }),
                "potentially pressed mouse button released; no next action");
            Require(!host.HasPotentiallyHeldInput, "mouse journal cleared after cleanup");
            using var lease = host.TryAcquireSession();
            Require(lease != null, "admission restored after successful mouse cleanup");
        });

        await check("MacroExt mouse click cancellation still releases possible held button", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            using var cancel = new CancellationTokenSource();
            host.OnSendMouseKey += (_, action) => { if (action == "click") cancel.Cancel(); };
            var result = await Run("click 3, 4\nlog 'forbidden'\n", host, cancel.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "cancelled click");
            Require(trace.SequenceEqual(new[] { "MOVE:3,4", "MOUSE:left:click", "MOUSE:left:up" }),
                "cleanup after normal-returning cancelled callback");
        });

        await check("MacroExt mouse click cleanup failure quarantines next session", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int releases = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("incomplete-click");
                if (action == "up" && ++releases == 1)
                    throw new InvalidOperationException("secret-release-fault");
            };
            var result = await Run("click 5, 6\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLEANUP",
                "cleanup failure takes precedence");
            Require(!result.ErrorMessage.Contains("secret-release-fault"), "cleanup fault redacted");
            Require(host.HasPotentiallyHeldInput, "read-only recovery signal set");
            Require(host.TryAcquireSession() == null, "uncertain mouse state quarantines admission");
            try
            {
                await host.MouseClickAsync(99, 99, CancellationToken.None);
                throw new Exception("unsafe second click was admitted");
            }
            catch (InvalidOperationException ex) when (ex.Message == "Mouse click recovery required") { }
            Require(trace.Count == 3, "quarantine rejects second click before moving cursor");
            await host.CleanupAsync(CancellationToken.None);
            using var recovered = host.TryAcquireSession();
            Require(recovered != null && releases == 2 && !host.HasPotentiallyHeldInput,
                "explicit retry recovers input state");
            Require(trace.SequenceEqual(new[] { "MOVE:5,6", "MOUSE:left:click",
                "MOUSE:left:up", "MOUSE:left:up" }), "retry only pending release");
        });

        await check("MacroExt failed mouse release cannot prevent keyboard cleanup", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int mouseReleases = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
                if (action == "up" && ++mouseReleases == 1)
                    throw new InvalidOperationException("mouse recovery failed");
            };
            var result = await Run("keydown 'Ctrl'\nclick 7, 8\n", host);
            Require(result.ErrorCode == "MM2-E-CLEANUP", "failed mouse recovery visible");
            Require(trace.SequenceEqual(new[] { "Ctrl:down", "MOVE:7,8", "MOUSE:left:click",
                "MOUSE:left:up", "Ctrl:up" }), "keyboard released despite mouse failure");
            Require(host.TryAcquireSession() == null, "remaining mouse quarantine");
            await host.CleanupAsync(CancellationToken.None);
            using var recovered = host.TryAcquireSession();
            Require(recovered != null, "recovery after mouse retry");
        });

        await check("MacroExt cancelled move never invents mouse button ownership", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            using var cancel = new CancellationTokenSource();
            host.OnMouseMove += (_, _) => cancel.Cancel();
            var result = await Run("click 9, 10\n", host, cancel.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "move cancellation");
            Require(trace.SequenceEqual(new[] { "MOVE:9,10" }),
                "no click or spurious release when cancellation preceded click");
            Require(!host.HasPotentiallyHeldInput, "no pending mouse state after move-only cancellation");
            using var lease = host.TryAcquireSession();
            Require(lease != null, "no quarantine after move-only cancellation");
        });

        await check("MacroExt failed mouse move cannot create pending click", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnMouseMove += (_, _) => throw new InvalidOperationException("move failed");
            var result = await Run("click 11, 12\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST",
                "move failure controlled");
            Require(trace.SequenceEqual(new[] { "MOVE:11,12" }), "no button dispatch or cleanup");
            using var lease = host.TryAcquireSession();
            Require(lease != null, "failed move does not quarantine mouse button");
        });

        await check("MacroExt nested mouse cleanup is rejected before partial callback finishes", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int rejected = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action != "click") return;
                Require(host.TryAcquireSession() == null, "cannot admit during pending click");
                try { host.CleanupAsync(CancellationToken.None).GetAwaiter().GetResult(); }
                catch (InvalidOperationException) { rejected++; }
            };
            var result = await Run("click 13, 14\n", host);
            Require(result.Status == MacroRunStatus.Completed && rejected == 1,
                "nested cleanup rejected and normal click completes");
            Require(trace.SequenceEqual(new[] { "MOVE:13,14", "MOUSE:left:click" }),
                "no nested up callback");
        });

        await check("MacroExt manual mouse recovery ignores cancelled execution token", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int releases = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
                if (action == "up" && ++releases == 1)
                    throw new InvalidOperationException("first cleanup failed");
            };
            var result = await Run("click 15, 16\n", host);
            Require(result.ErrorCode == "MM2-E-CLEANUP", "failed automatic cleanup");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await host.CleanupAsync(cancelled.Token);
            await host.CleanupAsync(CancellationToken.None);
            using var recovered = host.TryAcquireSession();
            Require(recovered != null && releases == 2, "cancelled token cannot block physical recovery");
        });

        await check("MacroExt missing mouse handler denies entire script before movement", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnMouseMove += (x, y) => trace.Add("MOVE");
            host.OnSendMouseKey += (_, _) => trace.Add("MOUSE");
            // Missing wheel handler means the declared mouse capability is absent.
            var result = await Run("log 'forbidden'\nclick 17, 18\n", host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "preflight prevents partial effects");
        });

        await check("MacroExt successful mouse click does not require recovery after later fault", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var result = await Run("click 19, 20\nkeyup 'Ctrl'\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST",
                "later unowned key-up rejected");
            Require(trace.SequenceEqual(new[] { "MOVE:19,20", "MOUSE:left:click" }),
                "no stale mouse journal after completed click");
        });
    }

    private static MacroExtEventHost Connected(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
        host.OnTypeText += _ => { };
        host.OnTestOut += _ => trace.Add("LOG");
        host.OnMouseMove += (x, y) => trace.Add("MOVE:" + x + "," + y);
        host.OnSendMouseKey += (button, action) => trace.Add("MOUSE:" + button + ":" + action);
        host.OnMouseWheel += (_, _) => { };
        return host;
    }

    private static async Task<MacroRunResult> Run(string source, MacroExtEventHost host,
        CancellationToken token = default)
    {
        var registry = new CommandRegistry();
        AutomationProvider.Register(registry, host);
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success, "compile: " + string.Join(";", compilation.Diagnostics));
        return await new MacroRuntime().RunAsync(compilation.Program!, registry, host,
            cancellationToken: token);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
