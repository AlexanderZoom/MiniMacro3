using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;

/// <summary>Literal flow facts shared by preflight and static type/return analyses.</summary>
internal static class StaticFlowTypingTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Known true assignment propagates exact type", () =>
            Reject("local x = true\nif true { x = 2 }\nif x { log \"bad\" }\n", "MM2-E-CONDITION-TYPE"));
        await check("Known false else assignment propagates exact type", () =>
            Reject("local x = true\nif false { x = true } else { x = 2 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Not true selects else for type flow", () =>
            Reject("local x = true\nif not true { x = true } else { x = 2 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("While false preserves previous type", () =>
            Reject("local x = 2\nwhile false { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Repeat zero preserves previous type", () =>
            Reject("local x = 2\nrepeat 0 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Descending for preserves previous type", () =>
            Reject("local x = 2\nfor i in 4..1 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Known true return infers numeric kind", () =>
            Reject("if Value() { log \"bad\" }\nproc Value() { if true { return 2 }"
                + " else { return true } }\n", "MM2-E-CONDITION-TYPE"));
        await check("Known false return infers string kind", () =>
            Reject("local x = abs(Value())\nproc Value() { if false { return 2ms }"
                + " else { return \"text\" } }\n", "MM2-E-BUILTIN-TYPE"));
        await check("Dead return in false branch is not a value-returning path", () =>
            Reject("local x = Value()\nproc Value() { if false { return 1 } }\n", "MM2-E-NOVALUE"));
        await check("Dead return in while false is not a value-returning path", () =>
            Reject("local x = Value()\nproc Value() { while false { return 1 } }\n", "MM2-E-NOVALUE"));
        await check("Dead return in repeat zero is not a value-returning path", () =>
            Reject("local x = Value()\nproc Value() { repeat 0 { return 1 } }\n", "MM2-E-NOVALUE"));
        await check("Dead return in descending for is not a value-returning path", () =>
            Reject("local x = Value()\nproc Value() { for i in 3..1 { return 1 } }\n", "MM2-E-NOVALUE"));
        await check("Return in known branch makes following return unreachable", () =>
            Reject("if Value() { log \"bad\" }\nproc Value() { if true { return 1 }"
                + " return true\n}\n", "MM2-E-CONDITION-TYPE"));
        await check("Return after dead branch retains boolean kind", () =>
            Accept("if Value() { log \"ok\" }\nproc Value() { if false { return 1 }"
                + " return true\n}\n"));
        await check("Compound known false avoids type poisoning", () =>
            Reject("local x = 2\nif flag() and false { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE", WithFlag()));
        await check("Compound known true propagates else-free type", () =>
            Reject("local x = true\nif flag() or true { x = 2 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE", WithFlag()));
        await check("Constant comparison propagates assigned type", () =>
            Reject("local x = true\nif (2 + 3) == 5 { x = 2 }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Arithmetic zero loop preserves type", () =>
            Reject("local x = 2\nrepeat 10 - 10 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Constant comparison excludes dead value return", () =>
            Reject("local x = Value()\nproc Value() { if (3 * 2) < 2 { return 1 } }\n",
                "MM2-E-NOVALUE"));
        await check("Compound boolean excludes dead value return", () =>
            Reject("local x = Value()\nproc Value() { if true and false { return 1 } }\n",
                "MM2-E-NOVALUE"));
        await check("Compound true selects exact return type", () =>
            Reject("if Value() { log \"bad\" }\nproc Value() { if flag() or true { return 2 }"
                + " else { return true } }\n", "MM2-E-CONDITION-TYPE", WithFlag()));
        await check("Unknown nonconstant compare stays conservative", () =>
            Accept("local x = 2\nif flag() == true { x = true }\n", WithFlag()));
        await check("Computed descending for preserves outer variable type", () =>
            Reject("local x = 7\nfor i in 2 + 2..3 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Comparison-false while preserves outer variable type", () =>
            Reject("local x = 7\nwhile 2 > 3 { x = true }\nif x { log \"bad\" }\n",
                "MM2-E-CONDITION-TYPE"));
        await check("Faulting constant does not falsely refine branch type", () =>
            Accept("local x = 7\nif 1 / 0 == 0 { x = true }\nif x { log \"runtime\" }\n"));
        await check("Dynamic branch assignment remains conservative", () =>
            Accept("local x = 2\nif flag() { x = true }\nif x { log \"runtime\" }\n",
                WithFlag()));
        await check("Dynamic branch return remains conservative", () =>
            Accept("if Value(true) { log \"runtime\" }\nproc Value(flag) {"
                + " if flag { return 1 } else { return true } }\n"));
    }

    private static Task Reject(string source, string code, CommandRegistry? registry = null)
    {
        var compiled = new MacroCompiler().Compile(source, registry ?? new CommandRegistry());
        Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == code),
            "expected " + code + ": " + string.Join(";", compiled.Diagnostics));
        return Task.CompletedTask;
    }

    private static Task Accept(string source, CommandRegistry? registry = null)
    {
        var compiled = new MacroCompiler().Compile(source, registry ?? new CommandRegistry());
        Assert(compiled.Success, "unexpected diagnostic: " + string.Join(";", compiled.Diagnostics));
        return Task.CompletedTask;
    }

    private static CommandRegistry WithFlag()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("flow", "1", "flag", "flag", CommandKind.Function,
            0, 0, "", (args, token) => Task.FromResult(MiniMacro2.Core.Runtime.MacroValue.From(false)),
            resultKind: MiniMacro2.Core.Runtime.MacroValueKind.Bool));
        return registry;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
