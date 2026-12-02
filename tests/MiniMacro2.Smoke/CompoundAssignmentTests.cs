using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class CompoundAssignmentTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("compound numeric assignments reuse arithmetic semantics", async () =>
        {
            var result = await Execute("""
                local value = 10
                value += 5
                value -= 3
                value *= 2
                value /= 6
                value %= 3
                log text(value)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:1" }),
                "numeric compound trace");
        });

        await check("compound plus and minus preserve string and duration rules", async () =>
        {
            var result = await Execute("""
                local textValue = "a"
                textValue += "b"
                local delay = 1s
                delay += 500ms
                delay -= 250ms
                log textValue
                log text(delay)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:ab", "LOG:1250ms" }),
                "string/duration compound trace");
        });

        await check("compound assignments reject known invalid operand types", () =>
        {
            foreach (string source in new[] {
                "local value = \"a\"\nvalue -= \"b\"\n",
                "local value = 1\nvalue += \"b\"\n",
                "local value = true\nvalue *= 2\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-BINARY-TYPE"),
                    "invalid compound type compiled");
            }
            return Task.CompletedTask;
        });

        await check("compound divide by zero is a controlled runtime fault", async () =>
        {
            var result = await Execute("""
                local value = 10
                value /= 0
                log "bad"
                """);
            Assert(result.Run.Status == MacroRunStatus.Faulted
                && result.Run.ErrorCode == "MM2-E-TYPE",
                "compound divide-by-zero status");
            Assert(result.Host.Trace.Count == 0, "divide-by-zero allowed later effect");
        });

        await check("compound assignment respects const and loop read-only bindings", () =>
        {
            var constant = new MacroCompiler().Compile(
                "const value = 1\nvalue += 1\n", new CommandRegistry());
            Assert(!constant.Success && constant.Program == null
                && constant.Diagnostics.Any(d => d.Code == "MM2-E-READONLY"),
                "compound const write compiled");

            var loop = new MacroCompiler().Compile(
                "for i in 1..2 {\ni += 1\n}\n", new CommandRegistry());
            Assert(!loop.Success && loop.Program == null
                && loop.Diagnostics.Any(d => d.Code == "MM2-E-LOOP-READONLY"),
                "compound loop-index write compiled");
            return Task.CompletedTask;
        });

        await check("compound assignment requires an existing variable", () =>
        {
            var result = new MacroCompiler().Compile("missing += 1\n", new CommandRegistry());
            Assert(!result.Success && result.Program == null
                && result.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN"),
                "unknown compound target compiled");
            return Task.CompletedTask;
        });

        await check("compound assignment preserves contextual exit local compatibility", async () =>
        {
            var result = await Execute("""
                local exit = 1
                exit += 2
                exit *= 3
                log text(exit)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:9" }),
                "compound contextual exit variable");
        });

        await check("compound RHS external function is preflighted and cancellable", async () =>
        {
            using var cts = new CancellationTokenSource();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("compound.cancel", "1", "rhs", "cancel_rhs",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.From(1.0));
                }, resultKind: MacroValueKind.Number, hasEffects: false));
            var compiled = Compile("local value = 1\nvalue += cancel_rhs()\nlog \"bad\"\n",
                registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled
                && run.ErrorCode == "MM2-E-CANCELLED", "compound suppressed cancellation");
            Assert(host.Trace.Count == 0, "cancelled compound produced effect");
        });

        await check("compound result obeys string and live binding budgets", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("""
                local value = "12"
                value += "345"
                log "bad"
                """, registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxStringBytes: 4);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-STRING-BUDGET",
                "compound result bypassed string budget");
            Assert(host.Trace.Count == 0, "budgeted compound produced effect");
        });

        await check("compound syntax is scalar-only and malformed forms fail closed", () =>
        {
            foreach (string source in new[] {
                "local values = [1]\nvalues[0] += 1\n",
                "local value = 1\nvalue + = 1\n",
                "local value = 1\nvalue +=\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null,
                    "invalid compound syntax compiled: " + source.Replace("\n", " "));
            }
            return Task.CompletedTask;
        });

        await check("public VariableStatement keeps legacy ctors and exposes assignment operator", () =>
        {
            var span = new SourceSpan("<test>", 1, 1, 0, 1);
            var value = new LiteralExpression(span, 1.0);
            var legacy = new VariableStatement(span, "x", value, false);
            var compound = new VariableStatement(span, "x", value, false, false, "+=");
            Assert(legacy.AssignmentOperator == "=" && compound.AssignmentOperator == "+=",
                "assignment operator metadata");
            try
            {
                _ = new VariableStatement(span, "x", value, true, false, "+=");
                throw new InvalidOperationException("compound declaration AST accepted");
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
