using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Real runtime-to-MacroExt FIFO admission, cancellation and physical
/// input recovery regression tests. Synthetic event callbacks only.</summary>
internal static class MacroExtAsyncAdmissionTests
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task Pending(MacroExtEventHost host, int count)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (host.AdmissionSnapshot.PendingWaiters != count && DateTime.UtcNow < until)
            await Task.Delay(5);
        Require(host.AdmissionSnapshot.PendingWaiters == count, "pending FIFO waiters " + count);
    }

    private static (CommandRegistry, CompiledProgram) Compile(string source, bool automation = false)
    {
        var registry = new CommandRegistry();
        if (automation) AutomationProvider.RegisterAll(registry);
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success, "compile: " + string.Join(";", compilation.Diagnostics));
        return (registry, compilation.Program!);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt async host admission has bounded constructor and ABI default", () =>
        {
            foreach (int limit in new[] { -1, 0, 4097 })
            {
                try { _ = new MacroExtEventHost(limit); throw new Exception("invalid queue accepted"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxPendingSessions") { }
            }
            var host = new MacroExtEventHost();
            Require(host.AdmissionSnapshot.SessionLimit == 1 &&
                host.AdmissionSnapshot.WaiterLimit > 0, "one physical host slot and bounded queue");
            return Task.CompletedTask;
        });

        await check("MacroExt immediate admission remains fail-fast", () =>
        {
            var host = new MacroExtEventHost(2);
            using var owner = host.TryAcquireSession();
            Require(owner != null && host.TryAcquireSession() == null, "second immediate caller refused");
            Require(host.AdmissionSnapshot.ActiveSessions == 1 &&
                host.AdmissionSnapshot.PendingWaiters == 0, "immediate refusal never queues");
            return Task.CompletedTask;
        });

        await check("MacroExt async FIFO is ordered, bounded and blocks immediate bypass", async () =>
        {
            var host = new MacroExtEventHost(2);
            var owner = host.TryAcquireSession();
            Require(owner != null, "first owner");
            var first = host.AcquireSessionAsync(CancellationToken.None);
            await Pending(host, 1);
            var second = host.AcquireSessionAsync(CancellationToken.None);
            await Pending(host, 2);
            Require(host.TryAcquireSession() == null &&
                await host.AcquireSessionAsync(CancellationToken.None) == null,
                "no bypass and full queue refused");
            owner!.Dispose();
            using (var firstLease = await first.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(firstLease != null && !second.IsCompleted, "first waiter owns slot");
            using (var secondLease = await second.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(secondLease != null, "second waiter follows first");
            Require(host.AdmissionSnapshot.ActiveSessions == 0 &&
                host.AdmissionSnapshot.PendingWaiters == 0, "no leaked leases or waiters");
        });

        await check("MacroExt cancelled head waiter does not steal next lease", async () =>
        {
            var host = new MacroExtEventHost(2);
            var owner = host.TryAcquireSession();
            using var stop = new CancellationTokenSource();
            var cancelled = host.AcquireSessionAsync(stop.Token);
            await Pending(host, 1);
            var next = host.AcquireSessionAsync(CancellationToken.None);
            await Pending(host, 2);
            stop.Cancel();
            try { await cancelled.WaitAsync(TimeSpan.FromSeconds(4)); throw new Exception("cancel ignored"); }
            catch (OperationCanceledException) { }
            await Pending(host, 1);
            owner!.Dispose();
            using var admitted = await next.WaitAsync(TimeSpan.FromSeconds(4));
            Require(admitted != null, "successor admitted");
        });

        await check("MacroExt pre-cancelled waiter has no side effects or lease", async () =>
        {
            var host = new MacroExtEventHost();
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            try { await host.AcquireSessionAsync(stop.Token); throw new Exception("cancel ignored"); }
            catch (OperationCanceledException) { }
            Require(host.AdmissionSnapshot.ActiveSessions == 0 &&
                host.AdmissionSnapshot.PendingWaiters == 0, "no reservation");
        });

        await check("MacroExt held key blocks async admission until physical cleanup", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            Require(host.HasPotentiallyHeldInput, "key journal records ownership");
            Require(await host.AcquireSessionAsync(CancellationToken.None) == null,
                "async lease denied during uncertain physical state");
            await host.CleanupAsync(CancellationToken.None);
            using var admitted = await host.AcquireSessionAsync(CancellationToken.None);
            Require(admitted != null && trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up" }),
                "recovery permits a new session");
        });

        await check("MacroExt mouse recovery failure denies async admission until retry", async () =>
        {
            var host = new MacroExtEventHost();
            int releases = 0;
            host.OnMouseMove += (_, _) => { };
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
                if (action == "up" && ++releases == 1)
                    throw new InvalidOperationException("failed first release");
            };
            try { await host.MouseClickAsync(1, 2, CancellationToken.None); }
            catch (InvalidOperationException ex) when (ex.Message == "partial click") { }
            try { await host.CleanupAsync(CancellationToken.None); }
            catch (InvalidOperationException ex) when (ex.Message == "Physical input cleanup failed") { }
            Require(host.HasPotentiallyHeldInput &&
                await host.AcquireSessionAsync(CancellationToken.None) == null,
                "unsafe mouse button quarantines async admission");
            await host.CleanupAsync(CancellationToken.None);
            using var admitted = await host.AcquireSessionAsync(CancellationToken.None);
            Require(admitted != null && releases == 2, "retry recovers mouse state");
        });

        await check("MacroExt async admission refuses a reentrant physical callback", async () =>
        {
            var host = new MacroExtEventHost();
            bool refused = false;
            host.OnTypeText += _ =>
                refused = host.AcquireSessionAsync(CancellationToken.None)
                    .GetAwaiter().GetResult() == null;
            await host.TypeAsync("synthetic", CancellationToken.None);
            Require(refused && host.AdmissionSnapshot.ActiveSessions == 0,
                "callback cannot reserve a second input session");
        });

        await check("MacroExt runtime opt-in queues and runs only after lease release", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnTestOut += trace.Add;
            var (registry, program) = Compile("log 'queued'\n");
            var owner = host.TryAcquireSession();
            var queued = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true, CaptureTrace = true });
            await Pending(host, 1);
            Require(trace.Count == 0 && registry.ActivitySnapshot().ActiveSessions == 1,
                "waiting script cannot run callbacks");
            owner!.Dispose();
            var result = await queued.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "queued" }), "queued macro executes once");
            Require(result.Trace.Count(x => x.Kind == "HostAdmissionRequested") == 1 &&
                result.Trace.Count(x => x.Kind == "HostAdmissionGranted") == 1,
                "runtime records host admission without argument payload");
        });

        await check("MacroExt runtime legacy mode remains immediate busy", async () =>
        {
            var host = new MacroExtEventHost();
            var (registry, program) = Compile("log 'forbidden'\n");
            using var owner = host.TryAcquireSession();
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.ErrorCode == "MM2-E-HOST-BUSY" &&
                host.AdmissionSnapshot.PendingWaiters == 0, "no implicit async queue");
        });

        await check("MacroExt runtime queued cancellation removes waiter without callback", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnTestOut += trace.Add;
            var (registry, program) = Compile("log 'forbidden'\n");
            using var owner = host.TryAcquireSession();
            using var stop = new CancellationTokenSource();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true }, stop.Token);
            await Pending(host, 1);
            stop.Cancel();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled && trace.Count == 0 &&
                host.AdmissionSnapshot.PendingWaiters == 0, "no callback or orphan waiter");
        });

        await check("MacroExt runtime host-only admission timeout preserves isolation", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnTestOut += trace.Add;
            var (registry, program) = Compile("log 'forbidden'\n");
            using var owner = host.TryAcquireSession();
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxHostAdmissionWait = TimeSpan.FromMilliseconds(70)
                })
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-HOST-ADMISSION-TIMEOUT" &&
                trace.Count == 0 && host.AdmissionSnapshot.PendingWaiters == 0,
                "timeout has no effects or queued residue");
        });

        await check("MacroExt input cleanup precedes queued session callbacks", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            var waitStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            host.OnTypeText += _ => { };
            host.OnTestOut += text => trace.Add("LOG:" + text);
            host.OnWaitAsync += (_, _) => { waitStarted.TrySetResult(true); return releaseWait.Task; };
            var (registry, firstProgram) = Compile("keydown 'Ctrl'\nwait 10ms\n", true);
            var secondCompilation = new MacroCompiler().Compile("log 'later'\n", registry);
            Require(secondCompilation.Success, "compile queued log");
            var first = new MacroRuntime().RunAsync(firstProgram, registry, host);
            await waitStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var second = new MacroRuntime().RunWithOptionsAsync(secondCompilation.Program!, registry,
                host, new MacroExecutionOptions { WaitForHostCapacity = true });
            await Pending(host, 1);
            Require(trace.SequenceEqual(new[] { "Ctrl:down" }), "second callback not started");
            releaseWait.TrySetResult(true);
            var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(4));
            var secondResult = await second.WaitAsync(TimeSpan.FromSeconds(4));
            Require(firstResult.Status == MacroRunStatus.Completed &&
                secondResult.Status == MacroRunStatus.Completed, "both sessions complete");
            Require(trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up", "LOG:later" }),
                "physical cleanup completes before next script callback");
        });

        await check("MacroExt independent hosts have independent async admission", async () =>
        {
            var first = new MacroExtEventHost();
            var second = new MacroExtEventHost();
            using var owner = first.TryAcquireSession();
            using var admitted = await second.AcquireSessionAsync(CancellationToken.None);
            Require(admitted != null && first.AdmissionSnapshot.ActiveSessions == 1 &&
                second.AdmissionSnapshot.ActiveSessions == 1, "separate physical hosts do not interfere");
        });
    }
}
