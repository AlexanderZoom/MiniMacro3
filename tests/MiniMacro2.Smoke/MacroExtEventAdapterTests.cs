using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class MacroExtEventAdapterTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt bridge dispatches legacy keyboard, mouse and text event shapes", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures",
                "macroext_event_bridge.mm2"));
            var result = await Run(source, host);
            Require(result.Status == MacroRunStatus.Completed, "completed: " + result.ErrorCode);
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl+S:press", "MOVE:5,7", "MOUSE:left:click",
                "MOVE:8,9", "WHEEL:-120:False", "TYPE:hello" }), "event shape/order");
        });
        await check("MacroExt bridge exposes OCR, pixel, windows and rule events", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var result = await Run("log ocr(\"Area\")\nlog pixel(1, 2)\n" +
                "if window_active(\"Editor\") {\nlog \"yes\"\n}\n" +
                "if rule(\"Ready\") {\nsr_execute(\"R\", \"go\")\n}\n" +
                "log sr_result(\"R\", \"B\", \"read\")\n", host);
            Require(result.Status == MacroRunStatus.Completed, "completed: " + result.ErrorCode);
            Require(trace.SequenceEqual(new[] { "OCR:Area", "LOG:seen", "PIXEL:1,2", "LOG:#A1b2C3",
                "WINDOW:Editor", "LOG:yes", "RULE:Ready", "SR:R:go", "SRRESULT:R:B:read", "LOG:ready" }),
                "event arguments/order");
        });
        await check("MacroExt bridge releases held keys after a successful run", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            var result = await Run("keydown \"Ctrl\"\n", host);
            Require(result.Status == MacroRunStatus.Completed, "completed");
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl:down", "KEY:Ctrl:up" }), "cleanup");
        });
        await check("MacroExt bridge releases held keys after cancellation in wait", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace, includeWaitHandler: false);
            using var cancelled = new CancellationTokenSource();
            host.OnWaitAsync += (delay, token) => { cancelled.Cancel(); return Task.CompletedTask; };
            var result = await Run("keydown \"Ctrl\"\nwait 50ms\nkey \"F1\"\n", host, cancelled.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "cancelled");
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl:down", "KEY:Ctrl:up" }), "no later effect");
        });
        await check("MacroExt bridge cleans up even when key-down subscriber fails", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendKeyboardKey += (keys, action) =>
            {
                if (action == "down") throw new InvalidOperationException("secret-from-subscriber");
            };
            var result = await Run("keydown \"Ctrl\"\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "fault");
            Require(!result.ErrorMessage.Contains("secret-from-subscriber"), "redaction");
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl:down", "KEY:Ctrl:up" }), "release attempted");
        });
        await check("MacroExt bridge rejects missing event group before prior effects", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnTestOut += s => trace.Add("LOG:" + s);
            host.OnSendKeyboardKey += (keys, action) => trace.Add("KEY");
            var result = await Run("log \"before\"\nkey \"F1\"\n", host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "preflight denial without effects");
        });
        await check("MacroExt bridge rejects missing callback without false success", async () =>
        {
            var host = new MacroExtEventHost();
            var result = await Run("log \"hello\"\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LOG",
                "no silent logging");
        });
        await check("MacroExt bridge validates key chords before external effect", async () =>
        {
            var trace = new List<string>();
            var result = await Run("key \"Ctrl++S\"\n", Connected(trace));
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0, "invalid chord");
        });
        await check("MacroExt bridge rejects invalid pixel result before log", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnGetPixel += (x, y) => "secret-not-a-color";
            host.OnTestOut += text => trace.Add(text);
            var result = await Run("log pixel(1, 2)\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST" &&
                trace.Count == 0 && !result.ErrorMessage.Contains("secret"), "bad color redacted");
        });
        await check("MacroExt bridge checks cancellation before first event", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            using var source = new CancellationTokenSource();
            source.Cancel();
            var result = await Run("key \"F1\"\n", host, source.Token);
            Require(result.Status == MacroRunStatus.Cancelled && trace.Count == 0, "no effects");
        });
        await check("MacroExt bridge instances isolate concurrent runs", async () =>
        {
            var first = new List<string>();
            var second = new List<string>();
            var results = await Task.WhenAll(Run("keydown \"Ctrl\"\n", Connected(first)),
                Run("keydown \"Alt\"\n", Connected(second)));
            Require(results.All(r => r.Status == MacroRunStatus.Completed), "both completed");
            Require(first.SequenceEqual(new[] { "KEY:Ctrl:down", "KEY:Ctrl:up" }), "first");
            Require(second.SequenceEqual(new[] { "KEY:Alt:down", "KEY:Alt:up" }), "second");
        });
        await check("MacroExt bridge supports legacy state query signatures", () =>
        {
            var host = Connected(new List<string>());
            Require(host.CheckKeyboardKey("Ctrl") && !host.CheckMouseKey("right"), "state queries");
            return Task.CompletedTask;
        });
        await check("MacroExt bridge uses the runtime host rather than registration event handlers", async () =>
        {
            var registrationTrace = new List<string>();
            var runtimeTrace = new List<string>();
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, Connected(registrationTrace));
            var compilation = new MacroCompiler().Compile("key \"F1\"\n", registry);
            Require(compilation.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compilation.Program!, registry,
                Connected(runtimeTrace));
            Require(result.Status == MacroRunStatus.Completed && registrationTrace.Count == 0,
                "registration host inert");
            Require(runtimeTrace.SequenceEqual(new[] { "KEY:F1:press" }), "runtime host events");
        });
        await check("MacroExt bridge cancellation between mouse events prevents click", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            using var source = new CancellationTokenSource();
            host.OnMouseMove += (x, y) => source.Cancel();
            var result = await Run("click 1, 2\n", host, source.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "cancelled");
            Require(trace.SequenceEqual(new[] { "MOVE:1,2" }), "click suppressed");
        });
        await check("MacroExt bridge cleanup attempts every held key after one release failure", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendKeyboardKey += (keys, action) =>
            {
                if (action == "up" && keys[0] == "Alt")
                    throw new InvalidOperationException("secret-key-release");
            };
            var result = await Run("keydown \"Ctrl\"\nkeydown \"Alt\"\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLEANUP",
                "cleanup failure surfaced");
            Require(trace.SequenceEqual(new[] { "KEY:Ctrl:down", "KEY:Alt:down",
                "KEY:Alt:up", "KEY:Ctrl:up" }), "all releases attempted");
            Require(!result.ErrorMessage.Contains("secret-key-release"), "cleanup redaction");
        });
        await check("Automation full pack registers without registration-time host", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            Require(registry.Snapshot().Commands.Count == 13, "all pack exports");
            var compiled = new MacroCompiler().Compile("key \"F1\"\n" +
                "log pixel(1, 2)\n", registry);
            Require(compiled.Success, "compile full pack");
            var trace = new List<string>();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, Connected(trace));
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "KEY:F1:press", "PIXEL:1,2", "LOG:#A1b2C3" }),
                "runtime-only host wiring");
        });
        await check("Automation full pack refuses incompatible runtime host before log", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var compiled = new MacroCompiler().Compile("log \"before\"\nkey \"F1\"\n", registry);
            Require(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry,
                new HostWithoutCleanup());
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-HOST-CONTRACT", "contract preflight");
        });
        await check("MacroExt bridge capability collection is immutable snapshot", () =>
        {
            var host = new MacroExtEventHost();
            var before = host.Capabilities;
            host.OnSendKeyboardKey += (keys, action) => { };
            host.OnTypeText += text => { };
            Require(!before.Contains("keyboard") && host.Capabilities.Contains("keyboard"), "snapshots");
            Require(before.Count == 0 && !(host.Capabilities is List<string>), "not mutable list");
            return Task.CompletedTask;
        });
    }

    private static MacroExtEventHost Connected(List<string> trace, bool includeWaitHandler = true)
    {
        var host = new MacroExtEventHost();
        host.OnSendKeyboardKey += (keys, action) => trace.Add("KEY:" + string.Join("+", keys) + ":" + action);
        host.OnSendMouseKey += (key, action) => trace.Add("MOUSE:" + key + ":" + action);
        host.OnTypeText += text => trace.Add("TYPE:" + text);
        host.OnMouseMove += (x, y) => trace.Add($"MOVE:{x},{y}");
        host.OnMouseWheel += (delta, horizontal) => trace.Add($"WHEEL:{delta}:{horizontal}");
        host.OnCheckKeyboardKey += key => key == "Ctrl";
        host.OnCheckMouseKey += key => key == "left";
        host.OnGetPixel += (x, y) => { trace.Add($"PIXEL:{x},{y}"); return "#A1b2C3"; };
        host.OnScreenRuleExecute += (name, command) => trace.Add($"SR:{name}:{command}");
        host.OnScreenRuleResult += (name, box, command) =>
        { trace.Add($"SRRESULT:{name}:{box}:{command}"); return "ready"; };
        host.OnRuleState += name => { trace.Add("RULE:" + name); return true; };
        host.OnReadOcr += name => { trace.Add("OCR:" + name); return "seen"; };
        host.OnWindowActive += title => { trace.Add("WINDOW:" + title); return title == "Editor"; };
        host.OnTestOut += message => trace.Add("LOG:" + message);
        if (includeWaitHandler)
            host.OnWaitAsync += (delay, token) => Task.CompletedTask;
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
