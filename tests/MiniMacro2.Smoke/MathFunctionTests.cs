using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class MathFunctionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("extended math functions return documented numeric results", async () =>
        {
            var result = await Execute("""
                log text(floor(2.9))
                log text(ceil(2.1))
                log text(clamp(10, 0, 5))
                log text(sqrt(9))
                log text(pow(2, 3))
                log text(sin(0))
                log text(cos(0))
                log text(atan2(0, 1))
                log text(distance(0, 0, 3, 4))
                log text(sign(-2))
                log text(round(1.25, 1))
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "math result status");
            Assert(result.Host.Trace.SequenceEqual(new[] {
                "LOG:2", "LOG:3", "LOG:5", "LOG:3", "LOG:8",
                "LOG:0", "LOG:1", "LOG:0", "LOG:5", "LOG:-1", "LOG:1.3"
            }), "math result trace: " + string.Join(",", result.Host.Trace));
        });

        await check("trigonometric functions use radians", async () =>
        {
            var result = await Execute("""
                local pi = atan2(0, -1)
                log text(abs(sin(pi / 2) - 1) < 0.000000000001)
                log text(abs(cos(pi) + 1) < 0.000000000001)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:true" }),
                "trigonometric radians");
        });

        await check("distance uses stable hypot and rejects unrepresentable distance", async () =>
        {
            var stable = await Execute("""
                local huge = pow(10, 200)
                local d = distance(0, 0, huge, huge)
                log text(d > huge)
                log text(d < huge * 2)
                """);
            Assert(stable.Run.Status == MacroRunStatus.Completed
                && stable.Host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:true" }),
                "stable distance");

            var overflow = await Execute("""
                local huge = pow(10, 308)
                local d = distance(-huge, 0, huge, 0)
                log "bad"
                """);
            Assert(overflow.Run.Status == MacroRunStatus.Faulted
                && overflow.Run.ErrorCode == "MM2-E-TYPE",
                "distance overflow status");
            Assert(overflow.Host.Trace.Count == 0, "distance overflow produced effect");
        });

        await check("randomfloat is deterministic by seed and half-open", async () =>
        {
            const string source = """
                local a = randomfloat(-10, 10)
                local b = randomfloat(-10, 10)
                log text(a >= -10 and a < 10)
                log text(b >= -10 and b < 10)
                log text(a)
                log text(b)
                """;
            var first = await Execute(source, randomSeed: 123);
            var second = await Execute(source, randomSeed: 123);
            Assert(first.Run.Status == MacroRunStatus.Completed
                && second.Run.Status == MacroRunStatus.Completed,
                "randomfloat status");
            Assert(first.Host.Trace[0] == "LOG:true" && first.Host.Trace[1] == "LOG:true",
                "randomfloat bounds");
            Assert(first.Host.Trace.SequenceEqual(second.Host.Trace),
                "randomfloat seed reproducibility");
        });

        await check("legacy random and one-argument round retain behavior", async () =>
        {
            var result = await Execute("""
                log text(round(2.5))
                log text(round(-2.5))
                local r = random(1, 2)
                log text(r)
                """, randomSeed: 1);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:3", "LOG:-3", "LOG:1" }),
                "legacy random/round behavior");
        });

        await check("math functions reject statically known non-number arguments", () =>
        {
            foreach (string source in new[] {
                "log text(sqrt(\"9\"))\n",
                "log text(distance(0, 0, 1, \"1\"))\n",
                "log text(round(1.2, \"1\"))\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-BUILTIN-TYPE"),
                    "invalid math type compiled");
            }
            return Task.CompletedTask;
        });

        await check("math arity is validated including round overload", () =>
        {
            foreach (string source in new[] {
                "log text(floor())\n",
                "log text(clamp(1, 2))\n",
                "log text(distance(1, 2, 3))\n",
                "log text(round())\n",
                "log text(round(1, 2, 3))\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"),
                    "invalid math arity compiled");
            }
            return Task.CompletedTask;
        });

        await check("invalid math domains and non-finite results fault safely", async () =>
        {
            foreach (string source in new[] {
                "log text(sqrt(-1))\n",
                "log text(clamp(1, 5, 2))\n",
                "log text(pow(-1, 0.5))\n",
                "log text(pow(pow(10, 308), 2))\n",
                "log text(randomfloat(1, 1))\n",
                "log text(round(1.25, 16))\n",
                "log text(round(1.25, 1.5))\n"
            })
            {
                var result = await Execute(source);
                Assert(result.Run.Status == MacroRunStatus.Faulted
                    && result.Run.ErrorCode == "MM2-E-TYPE",
                    "invalid math domain status: " + source.Trim());
                Assert(result.Host.Trace.Count == 0,
                    "invalid math domain produced effects");
            }
        });

        await check("external function overrides extension math builtin without type leakage", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy.math", "1", "floor", "floor",
                CommandKind.Function, 1, 1, "", (a, t) =>
                    Task.FromResult(MacroValue.From("provider:" + a[0].AsString())),
                argumentTypes: new[] { MacroValueKind.String },
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = Compile("log floor(\"x\")\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:provider:x" }),
                "provider math-name precedence");
        });

        await check("user procedure overrides extension math builtin when unambiguous", async () =>
        {
            var result = await Execute("""
                log floor("x")
                proc floor(value) {
                    return value + ":proc"
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:x:proc" }),
                "user proc math-name precedence/type leakage");
        });

        await check("external action with extension math name remains an action", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            registry.Register(new CommandDescriptor("legacy.math", "1", "sqrt-action", "sqrt",
                CommandKind.Action, 1, 1, "", (a, t) =>
                {
                    host.Trace.Add("SQRT-ACTION:" + a[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }));
            var compiled = Compile("sqrt \"legacy\"\nlog text(sqrt(9))\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "SQRT-ACTION:legacy", "LOG:3" }),
                "action math-name compatibility");
        });

        await check("math execution observes cancellation and step budget", async () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await Execute("log text(sqrt(9))\n", cancellationToken: cts.Token);
            Assert(cancelled.Run.Status == MacroRunStatus.Cancelled
                && cancelled.Run.ErrorCode == "MM2-E-CANCELLED",
                "math pre-cancellation");

            var registry = new CommandRegistry();
            var compiled = Compile("local x = sqrt(9)\nlog text(x)\n", registry);
            var host = new RecordingHost();
            var budgeted = await new MacroRuntime().RunAsync(compiled, registry, host, stepLimit: 1);
            Assert(budgeted.Status == MacroRunStatus.BudgetExceeded
                && budgeted.ErrorCode == "MM2-E-BUDGET",
                "math call step budget");
            Assert(host.Trace.Count == 0, "budgeted math produced effect");
        });
    }

    private static async Task<(MacroRunResult Run, RecordingHost Host)> Execute(string source,
        int randomSeed = 1, CancellationToken cancellationToken = default)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host,
            randomSeed: randomSeed, cancellationToken: cancellationToken);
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
