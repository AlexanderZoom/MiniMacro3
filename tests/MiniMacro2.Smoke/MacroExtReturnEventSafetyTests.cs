using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Protect value-returning and asynchronous MacroExt callbacks from
/// .NET multicast's last-return-value behavior. Synthetic callbacks only.</summary>
internal static class MacroExtReturnEventSafetyTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt ambiguous pixel provider is denied before logging", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnGetPixel += (x, y) => { trace.Add("pixel-first"); return "#123456"; };
            host.OnGetPixel += (x, y) => { trace.Add("pixel-second"); return "#654321"; };
            await AssertDenied(host, "log 'before'\nlog pixel(1, 2)\n", "screen", trace);
        });
        await check("MacroExt ambiguous OCR provider is denied before logging", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnReadOcr += area => { trace.Add("ocr-first"); return "first"; };
            host.OnReadOcr += area => { trace.Add("ocr-second"); return "second"; };
            await AssertDenied(host, "log 'before'\nlog ocr('Area')\n", "ocr", trace);
        });
        await check("MacroExt ambiguous window provider is denied before logging", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnWindowActive += title => { trace.Add("window-first"); return true; };
            host.OnWindowActive += title => { trace.Add("window-second"); return false; };
            await AssertDenied(host, "log 'before'\nlog text(window_active('Editor'))\n", "windows", trace);
        });
        await check("MacroExt ambiguous rule predicate is denied before logging", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnRuleState += name => { trace.Add("rule-first"); return true; };
            host.OnRuleState += name => { trace.Add("rule-second"); return false; };
            host.OnScreenRuleExecute += (name, command) => trace.Add("execute");
            host.OnScreenRuleResult += (name, box, command) => "ready";
            await AssertDenied(host, "log 'before'\nif rule('Ready') {\nlog 'yes'\n}\n",
                "screenrule", trace);
        });
        await check("MacroExt ambiguous rule result is denied before logging", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnRuleState += name => true;
            host.OnScreenRuleExecute += (name, command) => trace.Add("execute");
            host.OnScreenRuleResult += (name, box, command) =>
            { trace.Add("result-first"); return "first"; };
            host.OnScreenRuleResult += (name, box, command) =>
            { trace.Add("result-second"); return "second"; };
            await AssertDenied(host, "log 'before'\nlog sr_result('R','B','read')\n",
                "screenrule", trace);
        });
        await check("MacroExt single query handler restores capability after unsubscribe", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            Func<int, int, string> first = (x, y) => "#000000";
            Func<int, int, string> second = (x, y) => { trace.Add("pixel"); return "#ABCDEF"; };
            host.OnGetPixel += first;
            host.OnGetPixel += second;
            Require(!host.Capabilities.Contains("screen"), "ambiguous query unavailable");
            host.OnGetPixel -= first;
            Require(host.Capabilities.Contains("screen"), "single handler available");
            var result = await Run("log pixel(1,2)\n", host);
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "pixel", "LOG:#ABCDEF" }), "single handler invoked once");
        });
        await check("MacroExt runtime rechecks callback multiplicity after preflight", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnGetPixel += (x, y) => { trace.Add("pixel-first"); return "#123456"; };
            host.OnTestOut += text =>
            {
                trace.Add("LOG:" + text);
                host.OnGetPixel += (x, y) => { trace.Add("pixel-second"); return "#654321"; };
            };
            var result = await Run("log 'first'\nlog pixel(1,2)\n", host);
            Require(result.Status == MacroRunStatus.CapabilityMissing &&
                result.ErrorCode == "MM2-E-CAPABILITY",
                "post-preflight ambiguity is denied before query");
            Require(trace.SequenceEqual(new[] { "LOG:first" }),
                "no ambiguous query callback despite dynamic subscription");
        });
        await check("MacroExt duplicate keyboard-state query is rejected without invoking either", () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnCheckKeyboardKey += key => { trace.Add("first"); return true; };
            host.OnCheckKeyboardKey += key => { trace.Add("second"); return false; };
            RequireAmbiguous(() => host.CheckKeyboardKey("Ctrl"), "OnCheckKeyboardKey");
            Require(trace.Count == 0, "no query side effects");
            return Task.CompletedTask;
        });
        await check("MacroExt duplicate mouse-state query is rejected without invoking either", () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnCheckMouseKey += key => { trace.Add("first"); return true; };
            host.OnCheckMouseKey += key => { trace.Add("second"); return false; };
            RequireAmbiguous(() => host.CheckMouseKey("left"), "OnCheckMouseKey");
            Require(trace.Count == 0, "no query side effects");
            return Task.CompletedTask;
        });
        await check("MacroExt duplicate wait callbacks cannot start abandoned tasks", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnWaitAsync += (delay, token) => { trace.Add("wait-first"); return Task.CompletedTask; };
            host.OnWaitAsync += (delay, token) => { trace.Add("wait-second"); return Task.CompletedTask; };
            var result = await Run("wait 10ms\nlog 'forbidden'\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT",
                "wait ambiguity controlled");
            Require(trace.Count == 0, "no wait callback or subsequent effect");
        });
        await check("MacroExt null async wait task faults safely", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnWaitAsync += (delay, token) => null!;
            var result = await Run("wait 10ms\nlog 'forbidden'\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT",
                "null wait task controlled");
            Require(trace.Count == 0, "no later effects");
        });
        await check("MacroExt ambiguous wait still releases held keyboard", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            host.OnTypeText += text => { };
            host.OnWaitAsync += (delay, token) => Task.CompletedTask;
            host.OnWaitAsync += (delay, token) => Task.CompletedTask;
            var result = await Run("keydown 'Ctrl'\nwait 10ms\n", host);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT",
                "ambiguous wait faults");
            Require(trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up" }), "cleanup preserved");
            Require(!host.HasPotentiallyHeldInput, "journal cleared");
        });
        await check("MacroExt action multicast still invokes subscribers in order", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnTestOut += text => trace.Add("SECOND:" + text);
            var result = await Run("log 'hello'\n", host);
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "LOG:hello", "SECOND:hello" }), "action multicast unchanged");
        });
        await check("MacroExt missing state query still rejects without fallback false", () =>
        {
            var host = new MacroExtEventHost();
            try { host.CheckMouseKey("left"); throw new InvalidOperationException("unexpected success"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Missing host event handler")) { }
            return Task.CompletedTask;
        });
        await check("MacroExt single asynchronous wait still completes normally", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnWaitAsync += (delay, token) => { trace.Add("WAIT:" + delay.TotalMilliseconds); return Task.CompletedTask; };
            var result = await Run("wait 10ms\nlog 'done'\n", host);
            Require(result.Status == MacroRunStatus.Completed &&
                trace.SequenceEqual(new[] { "WAIT:10", "LOG:done" }), "single wait preserved");
        });
    }

    private static MacroExtEventHost Host(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnTestOut += text => trace.Add("LOG:" + text);
        return host;
    }

    private static async Task AssertDenied(MacroExtEventHost host, string script,
        string capability, List<string> trace)
    {
        Require(!host.Capabilities.Contains(capability), "ambiguous capability must not be advertised");
        var result = await Run(script, host);
        Require(result.Status == MacroRunStatus.CapabilityMissing &&
            result.ErrorCode == "MM2-E-CAPABILITY", "preflight must deny ambiguous provider");
        Require(trace.Count == 0, "preflight must block all effects");
    }

    private static async Task<MacroRunResult> Run(string source, MacroExtEventHost host)
    {
        var registry = new CommandRegistry();
        AutomationProvider.RegisterAll(registry);
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success, "compile: " + string.Join(";", compilation.Diagnostics));
        return await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
    }

    private static void RequireAmbiguous(Action action, string name)
    {
        try { action(); throw new InvalidOperationException("unexpected success"); }
        catch (InvalidOperationException ex) when (ex.Message == "Ambiguous host event handler: " + name) { }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
