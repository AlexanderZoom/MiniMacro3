using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ProcedureReturnTypeTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Literal numeric procedure return rejects boolean condition before effects", () =>
        {
            Reject("log \"before\"\nif Answer() { log \"bad\" }\nproc Answer() { return 42 }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Literal boolean procedure return rejects wait duration before effects", () =>
        {
            Reject("log \"before\"\nwait Ready()\nproc Ready() { return true }\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Literal string procedure return rejects numeric operator", () =>
        {
            Reject("local x = Label() * 2\nproc Label() { return \"a\" }\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Literal duration procedure return rejects boolean waituntil predicate", () =>
        {
            Reject("local x = waituntil(Delay(), 10ms)\nproc Delay() { return 5ms }\n",
                "MM2-E-WAITUNTIL-TYPE");
            return Task.CompletedTask;
        });
        await check("Nested numeric procedure return validates typed host command", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "take", "take", CommandKind.Action,
                1, 1, "", (v, t) => Task.FromResult(MacroValue.Unit),
                argumentTypes: new[] { MacroValueKind.Bool }));
            var result = new MacroCompiler().Compile("take Count()\nproc Count() { return 3 }\n", registry);
            Assert(!result.Success && result.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "host type");
            return Task.CompletedTask;
        });
        await check("Transitive known procedure results validate outer callers", () =>
        {
            Reject("if Outer() { log \"bad\" }\nproc Outer() { return Inner() }\n"
                + "proc Inner() { return 5 }\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Uniform nested branch return kinds inferred", () =>
        {
            Reject("if Select(true) { log \"bad\" }\nproc Select(flag) { if flag { return 1 } else { return 2 } }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Uniform loop return kind inferred conservatively", () =>
        {
            Reject("if Value() { log \"bad\" }\nproc Value() { repeat 1 { return 5 } }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Mixed return kinds remain unknown instead of guessing", () =>
        {
            Accept("proc Mixed(flag) { if flag { return 1 } else { return \"text\" } }\n"
                + "local result = Mixed(true)\n");
            return Task.CompletedTask;
        });
        await check("Parameter-dependent return kinds remain unknown", () =>
        {
            Accept("proc Identity(value) { return value }\nlocal x = Identity(2)\n");
            return Task.CompletedTask;
        });
        await check("Mixed unit and value returns remain unknown", () =>
        {
            Accept("proc Maybe(flag) { if flag { return } else { return 5 } }\n"
                + "local x = Maybe(false)\n");
            return Task.CompletedTask;
        });
        await check("Return after loop break cannot erase a provable numeric result", () =>
        {
            Reject("if Value() { log 'before' }\n"
                + "proc Value() {\nrepeat 1 {\nbreak\nreturn 'unreachable'\n}\nreturn 7\n}\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Return after loop continue cannot erase a provable duration result", () =>
        {
            Reject("if Delay() { log 'before' }\n"
                + "proc Delay() {\nrepeat 1 {\ncontinue\nreturn 'unreachable'\n}\nreturn 3ms\n}\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Reachable call result after loop jump remains executable", async () =>
        {
            await Trace("proc Value() {\nrepeat 1 {\nbreak\nreturn 'unreachable'\n}\nreturn 7\n}\n"
                + "log text(Value())\n", "LOG:7");
        });
        await check("Recursive return cycles do not hang compiler", () =>
        {
            Accept("proc A() { return B() }\nproc B() { return A() }\n"
                + "local x = A()\n");
            return Task.CompletedTask;
        });
        await check("Known result of procedure with default parameter executes", async () =>
        {
            await Trace("proc Count(n = 2) { return 3 * n }\nlog text(Count())\n", "LOG:6");
        });
        await check("Known string result executes through transitive procedure call", async () =>
        {
            await Trace("proc Outer() { return Inner() }\nproc Inner() { return \"hello\" }\n"
                + "log Outer()\n", "LOG:hello");
        });
        await check("Known bool return drives condition and short-circuit", async () =>
        {
            await Trace("proc Ready() { return true }\nif Ready() and true { log \"yes\" }\n", "LOG:yes");
        });
    }

    private static void Accept(string source)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(compiled.Success, "conservative compile: " + string.Join(";", compiled.Diagnostics));
    }

    private static void Reject(string source, string expectedCode)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(!compiled.Success && compiled.Program == null, "invalid source accepted");
        Assert(compiled.Diagnostics.Any(d => d.Code == expectedCode),
            "missing " + expectedCode + ": " + string.Join(";", compiled.Diagnostics));
    }

    private static async Task Trace(string source, params string[] expected)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Assert(result.Status == MacroRunStatus.Completed, "runtime: " + result.ErrorCode);
        Assert(host.Trace.SequenceEqual(expected), "trace: " + string.Join(";", host.Trace));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
