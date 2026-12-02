using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Positive, negative and E2E proofs for compulsory loop-return exits.</summary>
internal static class GuaranteedLoopFlowTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Repeat with guaranteed return excludes later denied action", () =>
            Completed("repeat 2 { return }\nsensitive\n"));
        await check("Arithmetic constant REPEAT enters once and returns", () =>
            Completed("repeat (5 - 4) { return }\nsensitive\n"));
        await check("Constant relational WHILE enters and returns", () =>
            Completed("while 1 < 2 { return }\nsensitive\n"));
        await check("Duration relational WHILE enters and returns", () =>
            Completed("while 5ms < 10ms { return }\nsensitive\n"));
        await check("Ascending constant FOR return excludes later denied action", () =>
            Completed("for i in (1 + 1)..3 { return }\nsensitive\n"));
        await check("WHILE true conditional returns exclude later denied action", () =>
            Completed("while true { if flag() { return } else { return } }\nsensitive\n"));
        await check("Negative valid FOR bounds still guarantee one return", () =>
            Completed("for i in -2..-1 { return }\nsensitive\n"));
        await check("Conditional return followed by return covers every loop path", () =>
            Completed("repeat 1 { if flag() { return }\nreturn }\nsensitive\n"));
        await check("Known false BREAK branch cannot defeat unconditional return", () =>
            Completed("while true { if false { break }\nreturn }\nsensitive\n"));
        await check("Nested compulsory return loop excludes later denied action", () =>
            Completed("repeat 1 { repeat 1 { return }\nbreak\n}\nsensitive\n"));
        await check("Known true result after dynamic left still invokes predicate", async () =>
        {
            int predicates = 0;
            var registry = Registry(() => predicates++);
            var host = new RecordingHost();
            var program = Compile("while flag() or true { return }\nsensitive\n", registry);
            var result = await new MacroRuntime().RunAsync(program, registry, host);
            Require(result.Status == MacroRunStatus.Completed && predicates == 1
                && host.Trace.Count == 0, "dynamic predicate evaluated precisely once");
        });
        await check("Zero REPEAT keeps subsequent denied action reachable", () =>
            Denied("repeat 0 { return }\nsensitive\n"));
        await check("Descending FOR keeps subsequent denied action reachable", () =>
            Denied("for i in 3..2 { return }\nsensitive\n"));
        await check("Unproven false branch leaves later command reachable", () =>
            Denied("while flag() { return }\nsensitive\n"));
        await check("Dynamic FOR start does not prove compulsory entry", () =>
            Denied("for i in iterations()..3 { return }\nsensitive\n"));
        await check("Dynamic count cannot prove compulsory iteration", () =>
            Denied("repeat iterations() { return }\nsensitive\n"));
        await check("Fractional count cannot prove runtime-valid iteration", () =>
            Denied("repeat 1.5 { return }\nsensitive\n"));
        await check("Out-of-range FOR cannot prove valid iteration", () =>
            Denied("for i in 1000001..1000002 { return }\nsensitive\n"));
        await check("WHILE dynamic condition cannot prove entry", () =>
            Denied("while flag() { return }\nsensitive\n"));
        await check("Direct BREAK keeps later denied action reachable", () =>
            Denied("repeat 1 { break\nreturn }\nsensitive\n"));
        await check("BREAK/CONTINUE hidden in both branches are not returns", () =>
            Denied("repeat 1 { if flag() { break } else { continue }\nreturn }\nsensitive\n"));
        await check("Mixed conditional BREAK and RETURN do not guarantee return", () =>
            Denied("repeat 1 { if flag() { break } else { return } }\nsensitive\n"));
        await check("Dynamic early exit never invokes predicate during denied preflight", async () =>
        {
            int calls = 0;
            var registry = Registry(() => calls++);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(Compile(
                "log 'must-not-run'\nrepeat 1 { if flag() { break } else { return } }\nsensitive\n",
                registry), registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && calls == 0
                && host.Trace.Count == 0, "preflight must remain side effect free");
        });
        await check("Compiler still rejects invalid signature in dead loop tail", () =>
            Reject("repeat 1 { return }\nsensitive(123)\n", "MM2-E-ARGCOUNT"));
        await check("Guaranteed REPEAT return makes trailing return type unreachable", () =>
            Reject("if Value() { log 'bad' }\nproc Value() { repeat 1 { return 3 }\nreturn true }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Guaranteed FOR return makes trailing return type unreachable", () =>
            Reject("if Value() { log 'bad' }\nproc Value() { for i in 1..2 { return 3 }\nreturn true }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Guaranteed WHILE return makes trailing return type unreachable", () =>
            Reject("if Value() { log 'bad' }\nproc Value() { while true { return 3 }\nreturn true }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Branch type join excludes path ending in compulsory loop return", () =>
            Reject("local x = true\nif flag() { repeat 1 { return } } else { x = 2 }\nif x { log 'bad' }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Mixed BREAK/RETURN still leaves later return type live", () =>
            Accept("if Value() { log 'ok' }\nproc Value() { repeat 1 { if flag() { break } else { return 3 } }\nreturn true }\n"));
        await check("Unknown loop count does not erase later return kind", () =>
            Accept("if Value(0) { log 'ok' }\nproc Value(n) { repeat n { return 3 }\nreturn true }\n"));
    }

    private static CommandRegistry Registry(Action? onFlag = null)
    {
        var registry = new CommandRegistry();
        registry.RegisterProvider(new[]
        {
            new CommandDescriptor("exit-proof", "1", "sensitive", "sensitive", CommandKind.Action,
                0, 0, "protected", (args, token) => Task.FromResult(MacroValue.Unit)),
            new CommandDescriptor("exit-proof", "1", "flag", "flag", CommandKind.Function,
                0, 0, "", (args, token) => {
                    onFlag?.Invoke();
                    return Task.FromResult(MacroValue.From(false));
                }, resultKind: MacroValueKind.Bool),
            new CommandDescriptor("exit-proof", "1", "iterations", "iterations", CommandKind.Function,
                0, 0, "", (args, token) => Task.FromResult(MacroValue.From(1.0)),
                resultKind: MacroValueKind.Number)
        });
        return registry;
    }
    private static CompiledProgram Compile(string code, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(code, registry);
        Require(result.Success && result.Program != null, "compile: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }
    private static async Task Completed(string code)
    {
        var registry = Registry();
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(Compile(code, registry), registry, host);
        Require(result.Status == MacroRunStatus.Completed && host.Trace.Count == 0,
            "compulsory return E2E: " + result.ErrorCode);
    }
    private static async Task Denied(string code)
    {
        var registry = Registry();
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(Compile("log 'must-not-run'\n" + code,
            registry), registry, host);
        Require(result.Status == MacroRunStatus.CapabilityMissing && result.ErrorCode == "MM2-E-CAPABILITY"
            && result.ProviderId == "exit-proof" && result.CommandId == "sensitive"
            && host.Trace.Count == 0, "missing capability must be detected before effects");
    }
    private static Task Reject(string code, string diagnostic)
    {
        var compilation = new MacroCompiler().Compile(code, Registry());
        Require(!compilation.Success && compilation.Diagnostics.Any(x => x.Code == diagnostic),
            "expected " + diagnostic + ": " + string.Join(";", compilation.Diagnostics));
        return Task.CompletedTask;
    }
    private static Task Accept(string code)
    {
        Compile(code, Registry());
        return Task.CompletedTask;
    }
    private static void Require(bool success, string explanation)
    {
        if (!success) throw new InvalidOperationException(explanation);
    }
}
