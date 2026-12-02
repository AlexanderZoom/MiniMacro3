using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class FlowSensitiveTypingTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Local literal return rejects wrong condition", () =>
        {
            Reject("if Value() { log \"bad\" }\nproc Value() { local x = 3\nreturn x\n}\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Local reassignment updates return type", () =>
        {
            Reject("wait Delay()\nproc Delay() { local x = 3ms\nx = true\nreturn x\n}\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Nested call chain propagates local return type", () =>
        {
            Reject("if Outer() { log \"bad\" }\nproc Outer() { local x = Inner()\nreturn x\n}\n"
                + "proc Inner() { local y = 5\nreturn y\n}\n", "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Branch return types are analyzed separately", () =>
        {
            Reject("wait Choose(true)\nproc Choose(flag) { if flag { local x = true\nreturn x\n}"
                + " else { local y = false\nreturn y\n} }\n", "MM2-E-WAIT-TYPE");
            return Task.CompletedTask;
        });
        await check("Uniform branch return kind is propagated", () =>
        {
            Reject("if Pick(true) { log \"bad\" }\nproc Pick(flag) { if flag { return 1 } else { return 2 } }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Loop index has numeric return kind", () =>
        {
            Reject("if Index() { log \"bad\" }\nproc Index() { for i in 1..2 { return i } }\n",
                "MM2-E-CONDITION-TYPE");
            return Task.CompletedTask;
        });
        await check("Unknown parameter type is not guessed from default", () =>
        {
            Accept("proc Choose(value = true) { return value }\nif Choose(false) { log \"okay\" }\n");
            return Task.CompletedTask;
        });
        await check("Unknown return after conditional assignment stays dynamic", () =>
        {
            Accept("proc Change(flag) { local x = 1\nif flag { x = \"hello\" }\nreturn x\n}\n"
                + "local y = Change(false)\n");
            return Task.CompletedTask;
        });
        await check("Unknown return after loop assignment stays dynamic", () =>
        {
            Accept("proc Change(count) { local x = 1\nrepeat count { x = \"hello\" }\nreturn x\n}\n"
                + "local y = Change(0)\n");
            return Task.CompletedTask;
        });
        await check("Different return kinds remain dynamic", () =>
        {
            Accept("proc Mixed(flag) { if flag { return 1 } else { return \"s\" } }\n"
                + "local y = Mixed(true)\n");
            return Task.CompletedTask;
        });
        await check("Recursive return type remains conservative", () =>
        {
            Accept("proc Recursive(n) { if n > 0 { return Recursive(n - 1) }\nreturn 1\n}\n"
                + "local x = Recursive(2)\n");
            return Task.CompletedTask;
        });
        await check("Local return propagates to typed plugin arguments", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "consume", "consume", CommandKind.Action,
                1, 1, "", (a, t) => Task.FromResult(MacroValue.Unit),
                argumentTypes: new[] { MacroValueKind.String }));
            var compiled = new MacroCompiler().Compile("consume Value()\nproc Value() { local x = 2\nreturn x\n}\n", registry);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-ARGTYPE"), "typed call gate");
            return Task.CompletedTask;
        });
        await check("Valid local string result executes", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("proc Word() { local x = \"hello\"\nreturn x\n}\nlog Word()\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:hello" }), "trace");
        });
    }

    private static void Reject(string script, string code)
    {
        var compiled = new MacroCompiler().Compile(script, new CommandRegistry());
        Assert(!compiled.Success && compiled.Program == null, "unexpected compile success");
        Assert(compiled.Diagnostics.Any(d => d.Code == code), "missing " + code + ": " + string.Join(";", compiled.Diagnostics));
    }

    private static void Accept(string script)
    {
        var compiled = new MacroCompiler().Compile(script, new CommandRegistry());
        Assert(compiled.Success, "over-rejection: " + string.Join(";", compiled.Diagnostics));
    }

    private static void Assert(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
