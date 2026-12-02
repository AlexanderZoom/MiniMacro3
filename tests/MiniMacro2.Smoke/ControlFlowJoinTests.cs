using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ControlFlowJoinTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Matching if/else assignments reject wrong condition", () =>
        {
            Reject("local x = true\nif true { x = 2 } else { x = 3 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Matching if/else assignments reject wrong wait", () =>
        {
            Reject("local x = 1\nif true { x = false } else { x = true }\nwait x\n",
                "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Mixed if/else assignment kinds remain dynamic", () =>
        {
            Accept("local x = 1\nif true { x = true } else { x = 2 }\nif x { log \"maybe\" }\n");
            return Task.CompletedTask;
        });
        await check("No else preserves old type only when unchanged", () =>
        {
            Reject("local x = 1\nif true { log \"yes\" }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            Accept("local x = 1\nif true { x = true }\nif x { log \"dynamic\" }\n");
            return Task.CompletedTask;
        });
        await check("Nested if/else joins matching assignments", () =>
        {
            Reject("local x = 1\nif true { if false { x = false } else { x = true } }"
                + " else { x = true }\nwait x\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Else-if chain joins all continuing branches", () =>
        {
            Reject("local x = 1\nif false { x = 3ms } else if true { x = 4ms }"
                + " else { x = 5ms }\nif x { log \"bad\" }\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Known true else-if excludes unreachable fallthrough type", () =>
        {
            Reject("local x = true\nif false { x = 3 } else if true { x = 4 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Branch local shadow does not change outer type", () =>
        {
            Reject("local x = 3\nif true { local x = true\nx = false }"
                + " else { local x = \"inner\" }\nif x { log \"bad\" }\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Assignment before shadow is retained", () =>
        {
            Reject("local x = 3\nif true { x = true\nlocal x = 1\nx = 2 }"
                + " else { x = false }\nwait x\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Returning branch excluded from continuation join", () =>
        {
            Reject("proc Choice(flag) { local x = 3\nif flag { return true }"
                + " else { x = false }\nreturn x\n}\nwait Choice(false)\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Procedure result tracks matching branch assignments", () =>
        {
            Reject("proc Choose(flag) { local x = true\nif flag { x = 3 }"
                + " else { x = 4 }\nreturn x\n}\nif Choose(true) { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Procedure result remains dynamic for mixed branch assignments", () =>
        {
            Accept("proc Choose(flag) { local x = 1\nif flag { x = false }"
                + " else { x = 4 }\nreturn x\n}\nif Choose(true) { log \"dynamic\" }\n");
            return Task.CompletedTask;
        });
        await check("Zero-iteration loop preserves the prior definite type", () =>
        {
            Reject("local x = 1\nrepeat 0 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Branch join validates typed plugin arguments before effects", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("test", "1", "consume", "consume", CommandKind.Action,
                1, 1, "", (args, token) => Task.FromResult(MacroValue.Unit),
                argumentTypes: new[] { MacroValueKind.String }));
            var script = "local x = \"initial\"\nif true { x = 3 } else { x = 4 }\nconsume x\n";
            var compiled = new MacroCompiler().Compile(script, registry);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "plugin gate");
            return Task.CompletedTask;
        });
        await check("Matching branch types execute with correct mock trace", async () =>
        {
            var registry = new CommandRegistry();
            var script = "local x = 0\nif false { x = 4 } else { x = 7 }\nlog text(x)\n";
            var compiled = new MacroCompiler().Compile(script, registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:7" }), "trace");
        });
        await check("Conditional early return preserves continuing value at runtime", async () =>
        {
            var registry = new CommandRegistry();
            var script = "proc Choice(flag) { local x = 3\nif flag { return 9 }"
                + " else { x = 5 }\nreturn x\n}\nlog text(Choice(false))\n";
            var compiled = new MacroCompiler().Compile(script, registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:5" }), "trace");
        });
        await check("Branch join never invokes provider at compile time", () =>
        {
            int invoked = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "condition", "condition", CommandKind.Function,
                0, 0, "", (args, token) =>
                {
                    invoked++;
                    return Task.FromResult(MacroValue.From(true));
                }, resultKind: MacroValueKind.Bool));
            var compiled = new MacroCompiler().Compile(
                "local x = 1\nif condition() { x = 3 } else { x = 4 }\nif x { log \"bad\" }\n", registry);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE")
                && invoked == 0, "compile must reject known wrong type without calling provider");
            return Task.CompletedTask;
        });
        await check("Nested lexical shadow does not contaminate join", () =>
        {
            Reject("local x = 1\nif true { if true { local x = false } }"
                + " else { local x = \"str\" }\nif x { log \"bad\" }\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("One branch returns, another retains original type", () =>
        {
            Reject("proc Value(flag) { local x = 2\nif flag { return 1 }"
                + " else { log \"continue\" }\nreturn x\n}\nif Value(false) { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Branch value mismatch faults at runtime without later effects", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("runtime.choice", "1", "choose", "choose",
                CommandKind.Function, 0, 0, "", (args, token) => Task.FromResult(MacroValue.From(true)),
                resultKind: MacroValueKind.Bool));
            var script = "local x = true\nif choose() { x = 3 }\nif x { log \"bad\" }\n";
            var compiled = new MacroCompiler().Compile(script, registry);
            Assert(compiled.Success, "truly dynamic branch must remain runtime-guarded");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && host.Trace.Count == 0, "runtime type guard");
        });
        await check("Join of two duration assignments permits wait", async () =>
        {
            var registry = new CommandRegistry();
            var script = "local delay = 0ms\nif true { delay = 2ms }"
                + " else { delay = 3ms }\nwait delay\nlog \"done\"\n";
            var compiled = new MacroCompiler().Compile(script, registry);
            Assert(compiled.Success, "duration compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Elapsed == TimeSpan.FromMilliseconds(2)
                && host.Trace.SequenceEqual(new[] { "LOG:done" }), "duration trace");
        });
    }

    private static void Reject(string source, string expected)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(!compiled.Success && compiled.Program == null, "unexpected success");
        Assert(compiled.Diagnostics.Any(d => d.Code == expected), "missing " + expected + ": "
            + string.Join(";", compiled.Diagnostics));
    }

    private static void Accept(string source)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(compiled.Success, "over-rejection: " + string.Join(";", compiled.Diagnostics));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
