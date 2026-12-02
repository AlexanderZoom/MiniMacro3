using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class ConstLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("const evaluates an ordinary expression once and remains readable", async () =>
        {
            var result = await Execute("""
                const baseValue = 2
                const computed = baseValue * 3
                log text(computed)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:6" }),
                "const expression/read");
        });

        await check("const scalar reassignment is rejected before effects", () =>
        {
            foreach (string source in new[] {
                "const value = 1\nvalue = 2\n",
                "const value = 1\nif true { value = 2 }\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-READONLY"),
                    "const reassignment compiled");
            }
            return Task.CompletedTask;
        });

        await check("const collection root rejects direct and nested indexed replacement", () =>
        {
            foreach (string source in new[] {
                "const values = [1,2]\nvalues[0] = 9\n",
                "const data = {\"items\": [{\"x\": 1}]}\ndata[\"items\"][0][\"x\"] = 9\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-READONLY"),
                    "const collection write compiled");
            }
            return Task.CompletedTask;
        });

        await check("const collection aliases remain immutable values not shared mutation", async () =>
        {
            var result = await Execute("""
                const original = [1, {"x": 2}]
                local copy = original
                copy[0] = 9
                copy[1]["x"] = 8
                log text(original[0])
                log text(original[1]["x"])
                log text(copy[0])
                log text(copy[1]["x"])
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] {
                    "LOG:1", "LOG:2", "LOG:9", "LOG:8"
                }), "const alias value semantics");
        });

        await check("const value passed to procedure can be rebound only in callee parameter", async () =>
        {
            var result = await Execute("""
                const original = [1]
                local changed = Change(original)
                log text(original[0])
                log text(changed[0])
                proc Change(value) {
                    value[0] = 2
                    return value
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:1", "LOG:2" }),
                "const parameter value semantics");
        });

        await check("local shadow can replace outer const without mutating it", async () =>
        {
            var result = await Execute("""
                const value = 1
                if true {
                    local value = 2
                    value = 3
                    log text(value)
                }
                log text(value)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:3", "LOG:1" }),
                "const lexical shadowing");
        });

        await check("catch-local names can shadow outer const bindings", async () =>
        {
            var result = await Execute("""
                const code = "outer"
                try {
                    local invalid = number("bad")
                } catch (code, message) {
                    code = "inner"
                    log code
                }
                log code
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:inner", "LOG:outer" }),
                "catch binding const shadow");
        });

        await check("const remains contextual for legacy action and local name", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            registry.Register(new CommandDescriptor("legacy.const", "1", "const-action", "const",
                CommandKind.Action, 1, 1, "", (a, t) =>
                {
                    host.Trace.Add("CONST:" + a[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }));
            var compiled = Compile("const \"legacy\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "CONST:legacy" }),
                "legacy const action compatibility");

            var local = await Execute("""
                local const = 1
                const = 2
                log text(const)
                """);
            Assert(local.Run.Status == MacroRunStatus.Completed
                && local.Host.Trace.SequenceEqual(new[] { "LOG:2" }),
                "legacy const local compatibility");
        });

        await check("const initializer observes cancellation", async () =>
        {
            using var cts = new CancellationTokenSource();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("const.cancel", "1", "value", "cancel_const",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.From(1.0));
                }, resultKind: MacroValueKind.Number, hasEffects: false));
            var compiled = Compile("const value = cancel_const()\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled
                && run.ErrorCode == "MM2-E-CANCELLED", "const suppressed cancellation");
            Assert(host.Trace.Count == 0, "cancelled const produced effect");
        });

        await check("const binding obeys runtime value budgets", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("const value = \"12345\"\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxStringBytes: 4);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-STRING-BUDGET", "const bypassed value budget");
            Assert(host.Trace.Count == 0, "budgeted const produced effect");
        });

        await check("const syntax rejects missing initializer and duplicate declaration", () =>
        {
            foreach (string source in new[] {
                "const value\n",
                "const value =\n",
                "const value = 1\nconst value = 2\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null,
                    "invalid const compiled: " + source.Replace("\n", " "));
            }
            return Task.CompletedTask;
        });

        await check("public VariableStatement legacy constructor remains compatible", () =>
        {
            var span = new SourceSpan("<test>", 1, 1, 0, 1);
            var value = new LiteralExpression(span, 1.0);
            var legacy = new VariableStatement(span, "x", value, true);
            var constant = new VariableStatement(span, "x", value, true, true);
            Assert(!legacy.ReadOnly && constant.ReadOnly,
                "VariableStatement read-only metadata");
            try
            {
                _ = new VariableStatement(span, "x", value, false, true);
                throw new InvalidOperationException("read-only assignment AST accepted");
            }
            catch (ArgumentException)
            {
            }
            return Task.CompletedTask;
        });
    }

    private static async Task<(MacroRunResult Run, RecordingHost Host)> Execute(string source)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host);
        return (run, host);
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
