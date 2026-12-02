using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Entry-scoped, side-effect-free capability preflight regression cases.</summary>
internal static class HostReachabilityTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Return excludes unreachable host command", async () =>
            await ExpectCompleted("log \"start\"\nreturn\nsensitive\n", "LOG:start"));
        await check("Nested procedure return excludes unreachable command", async () =>
            await ExpectCompleted("run Helper()\nlog \"done\"\nproc Helper() { return\nsensitive\n}\n", "LOG:done"));
        await check("Dead call after return does not pull provider requirements", async () =>
            await ExpectCompleted("return\nrun Dead()\nproc Dead() { sensitive\n}\n"));
        await check("Both dynamic branches return before sensitive command", async () =>
            await ExpectCompleted("run Stop(true)\nlog \"done\"\nproc Stop(enabled) {"
                + " if enabled { return } else { return }\nsensitive\n}\n", "LOG:done"));
        await check("Literal true excludes else host requirements", async () =>
            await ExpectCompleted("if true { log \"yes\" } else { sensitive }\n", "LOG:yes"));
        await check("Literal false excludes then host requirements", async () =>
            await ExpectCompleted("if false { sensitive } else { log \"no\" }\n", "LOG:no"));
        await check("Not false is known true", async () =>
            await ExpectCompleted("if not false { log \"yes\" } else { sensitive }\n", "LOG:yes"));
        await check("Literal false while excludes unreachable body", async () =>
            await ExpectCompleted("while false { sensitive }\nlog \"after\"\n", "LOG:after"));
        await check("Zero repeat excludes unreachable body", async () =>
            await ExpectCompleted("repeat 0 { sensitive }\nlog \"after\"\n", "LOG:after"));
        await check("Descending for excludes unreachable body", async () =>
            await ExpectCompleted("for i in 3..1 { sensitive }\nlog \"after\"\n", "LOG:after"));
        await check("Break excludes unreachable loop tail", async () =>
            await ExpectCompleted("repeat 1 { break\nsensitive\n}\nlog \"after\"\n", "LOG:after"));
        await check("Continue excludes unreachable loop tail", async () =>
            await ExpectCompleted("repeat 1 { continue\nsensitive\n}\nlog \"after\"\n", "LOG:after"));
        await check("False and skips capability predicate", async () =>
            await ExpectCompleted("if false and sensitive_check() { log \"bad\" }\nlog \"ok\"\n", "LOG:ok"));
        await check("True or skips capability predicate", async () =>
            await ExpectCompleted("if true or sensitive_check() { log \"ok\" }\n", "LOG:ok"));
        await check("Nested boolean identity skips prohibited branch", async () =>
            await ExpectCompleted("if flag() and false { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Dynamic left of false AND is still invoked", async () =>
        {
            int evaluated = 0;
            var (registry, host) = Setup(() => evaluated++);
            var result = await Execute("if flag() and false { sensitive }\nlog \"ok\"\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && evaluated == 1
                && host.Trace.SequenceEqual(new[] { "LOG:ok" }), "left side must execute once");
        });
        await check("Dynamic left of true OR still requires capability", async () =>
            await ExpectDenied("log \"before\"\nif sensitive_check() or true { log \"after\" }\n", "check"));
        await check("Dynamic left of false AND still requires capability", async () =>
            await ExpectDenied("log \"before\"\nif sensitive_check() and false { log \"after\" }\n", "check"));
        await check("Dynamic OR true makes protected branch reachable", async () =>
            await ExpectDenied("log \"before\"\nif flag() or true { sensitive }\n"));
        await check("True OR nested protected check short circuits", async () =>
            await ExpectCompleted("if true or (sensitive_check() and false) { log \"ok\" }\n", "LOG:ok"));
        await check("False AND nested protected check short circuits", async () =>
            await ExpectCompleted("if false and (sensitive_check() or true) { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("False condition by constant arithmetic comparison", async () =>
            await ExpectCompleted("if (2 * 3) < (1 + 2) { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("String constant equality skips prohibited branch", async () =>
            await ExpectCompleted("if \"a\" == \"b\" { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Boolean constant equality skips prohibited branch", async () =>
            await ExpectCompleted("if (true and false) == true { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Computed zero repeat skips protected body", async () =>
            await ExpectCompleted("repeat 2 - 2 { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Computed descending for skips protected body", async () =>
            await ExpectCompleted("for i in (2 + 2)..(1 + 1) { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Negative constant while skips protected body", async () =>
            await ExpectCompleted("while (-3) > 2 { sensitive }\nlog \"ok\"\n", "LOG:ok"));
        await check("Unknown division condition never bypasses capability", async () =>
            await ExpectDenied("log \"before\"\nif 1 / 0 == 1 { sensitive }\n"));
        await check("Duration relational proof excludes protected branch", async () =>
            await ExpectCompleted("if 10ms > 20ms { sensitive } else { log \"safe\" }\n", "LOG:safe"));
        await check("Unary arithmetic proof excludes protected branch", async () =>
            await ExpectCompleted("if -(1 + 2) >= 0 { sensitive } else { log \"safe\" }\n", "LOG:safe"));
        await check("Nested not and comparison select correct branch", async () =>
            await ExpectCompleted("if not (2 < 3 and false) { log \"safe\" } else { sensitive }\n", "LOG:safe"));
        await check("Dynamic OR true still invokes left predicate", async () =>
        {
            int calls = 0;
            var (registry, host) = Setup(() => calls++);
            var result = await Execute("if flag() or true { log \"safe\" } else { sensitive }\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && calls == 1
                && host.Trace.SequenceEqual(new[] { "LOG:safe" }), "left predicate evaluated once");
        });
        await check("Unknown AND true retains branch capability", async () =>
            await ExpectDenied("log \"before\"\nif flag() and true { sensitive }\n"));
        await check("Unknown OR false retains branch capability", async () =>
            await ExpectDenied("log \"before\"\nif flag() or false { sensitive }\n"));
        await check("Constant comparison still binds unreachable unknown action", () =>
        {
            var compiled = new MacroCompiler().Compile("if 1 < 2 { log \"safe\" } else { absent_action }\n",
                new CommandRegistry());
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
                "all branches require static binding");
            return Task.CompletedTask;
        });
        await check("Uncalled procedure has no capability requirement", async () =>
            await ExpectCompleted("log \"ok\"\nproc Unused() { sensitive\n}\n", "LOG:ok"));
        await check("Dynamic branch still requires capability before effects", async () =>
            await ExpectDenied("log \"before\"\nif flag() { sensitive }\n"));
        await check("Reachable literal branch denies before effects", async () =>
            await ExpectDenied("log \"before\"\nif true { sensitive }\n"));
        await check("Reachable repeat body denies before effects", async () =>
            await ExpectDenied("log \"before\"\nrepeat 1 { sensitive }\n"));
        await check("Reachable while body denies before effects", async () =>
            await ExpectDenied("log \"before\"\nwhile true { sensitive\nbreak\n}\n"));
        await check("Reachable for body denies before effects", async () =>
            await ExpectDenied("log \"before\"\nfor i in 1..2 { sensitive }\n"));
        await check("True and requires capability predicate", async () =>
            await ExpectDenied("log \"before\"\nif true and sensitive_check() { log \"after\" }\n", "check"));
        await check("False or requires capability predicate", async () =>
            await ExpectDenied("log \"before\"\nif false or sensitive_check() { log \"after\" }\n", "check"));
        await check("Unreachable unknown action still fails static binding", () =>
        {
            var compiled = new MacroCompiler().Compile("if false { absent_action }\n", new CommandRegistry());
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
                "unreachable source still requires valid bindings");
            return Task.CompletedTask;
        });
        await check("Unreachable invalid signature still fails static binding", () =>
        {
            var (registry, _) = Setup();
            var compiled = new MacroCompiler().Compile("if false { sensitive 1 }\n", registry);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"),
                "unreachable source still requires valid arity");
            return Task.CompletedTask;
        });
        await check("Reachable action executes once with available capability", async () =>
        {
            int invoked = 0;
            var (registry, host) = Setup(onAction: () => invoked++);
            host.CapabilitySet.Add("sensitive-cap");
            var result = await Execute("if true { sensitive }\nlog \"done\"\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && invoked == 1
                && host.Trace.SequenceEqual(new[] { "LOG:done" }), "real callback exactly once");
        });
        await check("Unknown branch does not run predicate during preflight", async () =>
        {
            int evaluated = 0;
            var (registry, host) = Setup(() => evaluated++);
            var result = await Execute("log \"before\"\nif flag() { sensitive }\n", registry, host);
            Assert(result.Status == MacroRunStatus.CapabilityMissing && evaluated == 0
                && host.Trace.Count == 0, "preflight must not execute user code");
        });
        await check("Known false branch executes no provider callback", async () =>
        {
            int evaluated = 0;
            var (registry, host) = Setup(() => evaluated++);
            var result = await Execute("if false { sensitive }\nlog \"ok\"\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && evaluated == 0
                && host.Trace.SequenceEqual(new[] { "LOG:ok" }), "no speculative host callback");
        });
    }

    private static async Task ExpectCompleted(string script, params string[] trace)
    {
        var (registry, host) = Setup();
        var result = await Execute(script, registry, host);
        Assert(result.Status == MacroRunStatus.Completed, result.ErrorCode + ": " + result.ErrorMessage);
        Assert(host.Trace.SequenceEqual(trace), "trace mismatch: " + string.Join(",", host.Trace));
    }

    private static async Task ExpectDenied(string script, string commandId = "sensitive")
    {
        var (registry, host) = Setup();
        var result = await Execute(script, registry, host);
        Assert(result.Status == MacroRunStatus.CapabilityMissing && result.ErrorCode == "MM2-E-CAPABILITY",
            "missing capability must deny before effects");
        Assert(result.ProviderId == "reachability" && result.CommandId == commandId, "stable command identity");
        Assert(host.Trace.Count == 0, "preflight must block all effects");
    }

    private static (CommandRegistry Registry, RecordingHost Host) Setup(Action? onPredicate = null,
        Action? onAction = null)
    {
        var registry = new CommandRegistry();
        registry.RegisterProvider(new[]
        {
            new CommandDescriptor("reachability", "1", "sensitive", "sensitive", CommandKind.Action,
                0, 0, "sensitive-cap", (a, t) =>
                {
                    onAction?.Invoke();
                    return Task.FromResult(MacroValue.Unit);
                }),
            new CommandDescriptor("reachability", "1", "check", "sensitive_check", CommandKind.Function,
                0, 0, "sensitive-cap", (a, t) => Task.FromResult(MacroValue.From(true)),
                resultKind: MacroValueKind.Bool),
            new CommandDescriptor("reachability", "1", "flag", "flag", CommandKind.Function,
                0, 0, "", (a, t) =>
                {
                    onPredicate?.Invoke();
                    return Task.FromResult(MacroValue.From(false));
                }, resultKind: MacroValueKind.Bool)
        });
        return (registry, new RecordingHost());
    }

    private static async Task<MacroRunResult> Execute(string script, CommandRegistry registry, RecordingHost host)
    {
        var compiled = new MacroCompiler().Compile(script, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
