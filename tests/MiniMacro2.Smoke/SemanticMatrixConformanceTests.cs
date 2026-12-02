using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Acceptance SEM-01..SEM-12: executable contracts, errors and effect isolation.</summary>
internal static class SemanticMatrixConformanceTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task Trace(string source, params string[] expected)
    {
        var registry = new CommandRegistry();
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success && result.Program != null,
            "semantic positive compilation: " + string.Join(";", result.Diagnostics));
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(result.Program!, registry, host);
        Require(run.Status == MacroRunStatus.Completed, "semantic positive runtime: " + run.ErrorCode);
        Require(host.Trace.SequenceEqual(expected), "semantic trace: " + string.Join(";", host.Trace));
    }

    private static void Reject(string source, string diagnostic)
    {
        var registry = new CommandRegistry();
        var result = new MacroCompiler().Compile("log 'SHOULD_NOT_RUN'\n" + source, registry);
        Require(!result.Success && result.Program == null &&
            result.Diagnostics.Any(d => d.Code == diagnostic),
            "semantic negative " + diagnostic + ": " + string.Join(";", result.Diagnostics));
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("SEM-01 lexical scope shadows without escaping and duplicate locals fail", async () =>
        {
            await Trace("local v = 2\nif true { local v = 7\nlog text(v) }\nlog text(v)\n",
                "LOG:7", "LOG:2");
            Reject("local v = 1\nlocal v = 2\n", "MM2-E-NAME-DUP");
            Reject("v = 2\n", "MM2-E-UNKNOWN");
        });

        await check("SEM-02 local requires initializer and block locals never become global", async () =>
        {
            await Trace("local value = 3\nlog text(value)\n", "LOG:3");
            Reject("local missing\n", "MM2-E-PARSE");
            Reject("local value = value + 1\n", "MM2-E-UNKNOWN");
            Reject("if true { local internal = 1 }\nlog internal\n", "MM2-E-UNKNOWN");
        });

        await check("SEM-03 conditions and negation never coerce numbers into booleans", async () =>
        {
            await Trace("if not false and true { log 'bool' }\n", "LOG:bool");
            Reject("if 1 { log 'incorrect' }\n", "MM2-E-CONDITION-TYPE");
            Reject("if not 0 { log 'incorrect' }\n", "MM2-E-UNARY-TYPE");
        });

        await check("SEM-04 numeric faults reject zero division and nonfinite overflow", async () =>
        {
            await Trace("log text(9 / 3)\nlog text(7 % 3)\n", "LOG:3", "LOG:1");
            await RuntimeFault("log text(1 / 0)\n", "MM2-E-TYPE");
            await RuntimeFault("log text(number('1e308') * number('1e308'))\n", "MM2-E-TYPE");
        });

        await check("SEM-05 string concatenation and explicit text conversion are strict", async () =>
        {
            await Trace("log ('a' + 'b')\nlog text(12)\nlog 'first\\nsecond'\n",
                "LOG:ab", "LOG:12", "LOG:first\nsecond");
            Reject("log 'bad\\q'\n", "MM2-E-STRING");
            Reject("local v = 12 + 'oops'\n", "MM2-E-BINARY-TYPE");
        });

        await check("SEM-06 comparisons require compatible operand kinds and no chains", async () =>
        {
            await Trace("if 5ms == 5ms and 'A' != 'a' and 2 < 3 { log 'compare' }\n", "LOG:compare");
            Reject("local v = 1 == '1'\n", "MM2-E-BINARY-TYPE");
            Reject("local v = 1 < 2 < 3\n", "MM2-E-COMPARE-CHAIN");
        });

        await check("SEM-07 literal defaults are positional and mandatory arguments lead", async () =>
        {
            await Trace("proc Add(a, b = 4) { return a + b }\nlog text(Add(3))\n",
                "LOG:7");
            Reject("proc Add(a = 2, b) { return a + b }\n", "MM2-E-PARAM-ORDER");
            Reject("proc Add(a = 1 + 2) { return a }\n", "MM2-E-PARAM-DEFAULT");
            Reject("proc Add(a = -1s) { return a }\n", "MM2-E-PARAM-DEFAULT");
        });

        await check("SEM-08 argument effects evaluate left-to-right exactly once", async () =>
        {
            var order = new List<string>();
            var registry = new CommandRegistry();
            int serial = 0;
            registry.Register(new CommandDescriptor("sem.fixture", "1", "step", "next_value",
                CommandKind.Function, 0, 0, "", (args, token) =>
                {
                    serial++;
                    order.Add("NEXT:" + serial);
                    return Task.FromResult(MacroValue.From((double)serial));
                }, resultKind: MacroValueKind.Number));
            registry.Register(new CommandDescriptor("sem.fixture", "1", "emit", "emit_pair",
                CommandKind.Action, 2, 2, "", (args, token) =>
                {
                    order.Add("PAIR:" + args[0].AsNumber() + "," + args[1].AsNumber());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.Number, MacroValueKind.Number }));
            var compiled = new MacroCompiler().Compile("emit_pair next_value(), next_value()\n", registry);
            Require(compiled.Success && compiled.Program != null, "ordered arguments compile");
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Require(run.Status == MacroRunStatus.Completed && order.SequenceEqual(new[] {
                "NEXT:1", "NEXT:2", "PAIR:1,2" }), "evaluation order and exactly once");
            var wrong = new MacroCompiler().Compile("emit_pair next_value()\n", registry);
            Require(!wrong.Success && wrong.Program == null &&
                wrong.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT") && serial == 2,
                "incorrect arity rejected before callback");
        });

        await check("SEM-09 value returns work and unit cannot be consumed as value", async () =>
        {
            await Trace("proc Yes() { return 6 }\nlog text(Yes())\n", "LOG:6");
            await Trace("proc NoValue() { return }\nrun NoValue()\nlog 'after'\n", "LOG:after");
            Reject("proc NoValue() { return }\nlog text(NoValue())\n", "MM2-E-NOVALUE");
        });

        await check("SEM-10 stable catalog binding rejects missing provider and stale versions", async () =>
        {
            var registry = new CommandRegistry();
            int invoked = 0;
            registry.Register(new CommandDescriptor("semantic.provider", "1", "emit", "external_emit",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    invoked++;
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = new MacroCompiler().Compile("external_emit\n", registry);
            Require(compiled.Success && compiled.Program != null, "stable provider binding");
            var host = new RecordingHost();
            Require((await new MacroRuntime().RunAsync(compiled.Program!, registry, host)).Status ==
                MacroRunStatus.Completed && invoked == 1, "stable provider runs once");
            registry.ReplaceProvider("semantic.provider", new[] {
                new CommandDescriptor("semantic.provider", "2", "emit", "external_emit",
                    CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)) });
            var stale = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(stale.Status == MacroRunStatus.CatalogMismatch && invoked == 1,
                "stale provider contract cannot invoke old callback");
            Reject("unknown_command\n", "MM2-E-UNKNOWN-COMMAND");
        });

        await check("SEM-11 ambiguous or reserved names are rejected instead of selected", () =>
        {
            Reject("proc Calc() { return 1 }\nproc Calc() { return 2 }\n", "MM2-E-NAME-DUP");
            Reject("proc text() { return 1 }\n", "MM2-E-NAME-DUP");
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("sem.a", "1", "emit", "duplicate_export",
                CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            bool collided = false;
            try
            {
                registry.Register(new CommandDescriptor("sem.b", "1", "emit", "duplicate_export",
                    CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            }
            catch (InvalidOperationException) { collided = true; }
            Require(collided && registry.Snapshot().Commands.Count == 1,
                "cross-provider collision is atomic");
            var clash = new MacroCompiler().Compile("proc duplicate_export() { return 1 }\n", registry);
            Require(!clash.Success && clash.Diagnostics.Any(d => d.Code == "MM2-E-NAME-DUP"),
                "external export conflicts with local procedure name");
            return Task.CompletedTask;
        });

        await check("SEM-12 recursive calls stop at depth 65 with controlled stack", async () =>
        {
            const string source = "proc Recurse(n) { if n == 0 { return 0 } return Recurse(n - 1) }\n";
            await Trace(source + "log text(Recurse(62))\n", "LOG:0");
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(source + "log text(Recurse(65))\n", registry);
            Require(compiled.Success && compiled.Program != null, "recursive source compiles");
            var host = new RecordingHost();
            var failed = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(failed.Status == MacroRunStatus.Faulted && failed.ErrorCode == "MM2-E-DEPTH" &&
                failed.CallStack.Count > 0 && host.Trace.Count == 0, "bounded call depth and stack");
        });
    }

    private static async Task RuntimeFault(string source, string code)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null,
            "runtime negative must compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == code &&
            host.Trace.Count == 0, "controlled numeric failure: " + result.ErrorCode);
    }
}
