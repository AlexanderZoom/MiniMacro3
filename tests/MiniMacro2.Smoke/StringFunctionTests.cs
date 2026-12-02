using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class StringFunctionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("extended string functions use ordinal deterministic semantics", async () =>
        {
            var result = await Execute("""
                log replace("AaA", "A", "x")
                local parts = split("a,,b,", ",")
                log text(length(parts))
                log parts[0]
                log parts[1]
                log parts[2]
                log parts[3]
                log join(parts, "|")
                log text(startswith("Alpha", "Al"))
                log text(endswith("Alpha", "ha"))
                log text(isnumber("12.5"))
                log text(isnumber("NaN"))
                log text(isempty(""))
                log text(isempty(" "))
                log format("x={0}; flag={1}; {{ok}}", 2, true)
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "string function status");
            Assert(result.Host.Trace.SequenceEqual(new[] {
                "LOG:xax", "LOG:4", "LOG:a", "LOG:", "LOG:b", "LOG:",
                "LOG:a||b|", "LOG:true", "LOG:true", "LOG:true", "LOG:false",
                "LOG:true", "LOG:false", "LOG:x=2; flag=true; {ok}"
            }), "string function trace: " + string.Join(",", result.Host.Trace));
        });

        await check("string matching is ordinal case-sensitive Unicode", async () =>
        {
            var result = await Execute("""
                log text(startswith("Äpfel", "ä"))
                log text(endswith("Straße", "SSE"))
                log replace("ÅAÅ", "Å", "x")
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] {
                    "LOG:false", "LOG:false", "LOG:xAx"
                }), "ordinal string semantics");
        });

        await check("empty string edge semantics are explicit", async () =>
        {
            var ok = await Execute("""
                log text(startswith("x", ""))
                log text(endswith("x", ""))
                log join(["a", "b"], "")
                """);
            Assert(ok.Run.Status == MacroRunStatus.Completed
                && ok.Host.Trace.SequenceEqual(new[] { "LOG:true", "LOG:true", "LOG:ab" }),
                "empty prefix/separator semantics");

            foreach (string source in new[] {
                "log replace(\"abc\", \"\", \"x\")\n",
                "local parts = split(\"abc\", \"\")\nlog \"bad\"\n"
            })
            {
                var failed = await Execute(source);
                Assert(failed.Run.Status == MacroRunStatus.Faulted
                    && failed.Run.ErrorCode == "MM2-E-TYPE",
                    "empty replace/split separator status");
                Assert(failed.Host.Trace.Count == 0,
                    "empty replace/split separator produced effect");
            }
        });

        await check("join requires string array elements at runtime", async () =>
        {
            var result = await Execute("""
                local values = ["a", 2]
                log join(values, ",")
                log "bad"
                """);
            Assert(result.Run.Status == MacroRunStatus.Faulted
                && result.Run.ErrorCode == "MM2-E-TYPE", "join mixed array status");
            Assert(result.Host.Trace.Count == 0, "join mixed array produced effect");
        });

        await check("string functions reject statically known wrong argument kinds", () =>
        {
            foreach (string source in new[] {
                "log replace(1, \"a\", \"b\")\n",
                "log text(startswith(\"a\", 1))\n",
                "log text(isnumber(1))\n",
                "log join(\"not-array\", \",\")\n",
                "log format(1, \"x\")\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null
                    && result.Diagnostics.Any(d => d.Code == "MM2-E-BUILTIN-TYPE"),
                    "invalid string type compiled");
            }
            return Task.CompletedTask;
        });

        await check("format rejects malformed or missing placeholders", async () =>
        {
            foreach (string template in new[] { "{", "}", "{}", "{0:00}", "{1}" })
            {
                string escaped = template.Replace("\\", "\\\\").Replace("\"", "\\\"");
                var result = await Execute(
                    "local value = format(\"" + escaped + "\", 1)\nlog \"bad\"\n");
                Assert(result.Run.Status == MacroRunStatus.Faulted
                    && result.Run.ErrorCode == "MM2-E-TYPE",
                    "invalid format status: " + template);
                Assert(result.Host.Trace.Count == 0, "invalid format produced effect");
            }
        });

        await check("format arity is bounded", () =>
        {
            var none = new MacroCompiler().Compile("log format()\n", new CommandRegistry());
            Assert(!none.Success && none.Program == null
                && none.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"),
                "format zero args compiled");

            string args = string.Join(", ", Enumerable.Repeat("1", 16));
            var tooMany = new MacroCompiler().Compile(
                "log format(\"x\", " + args + ")\n", new CommandRegistry());
            Assert(!tooMany.Success && tooMany.Program == null
                && tooMany.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"),
                "format excessive args compiled");
            return Task.CompletedTask;
        });

        await check("split result is bounded before oversized collection escapes", async () =>
        {
            string sourceValue = string.Join(",", Enumerable.Repeat("x", 4097));
            var result = await Execute(
                "local parts = split(\"" + sourceValue + "\", \",\")\nlog \"bad\"\n");
            Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                && result.Run.ErrorCode == "MM2-E-COLLECTION-BUDGET",
                "split collection budget");
            Assert(result.Host.Trace.Count == 0, "oversized split produced effect");
        });

        await check("replace and format enforce bounded output before large expansion", async () =>
        {
            string sourceValue = new string('a', 1024);
            string replacement = new string('b', 2048);
            var replaceResult = await Execute(
                "local value = replace(\"" + sourceValue + "\", \"a\", \""
                + replacement + "\")\nlog \"bad\"\n");
            Assert(replaceResult.Run.Status == MacroRunStatus.BudgetExceeded
                && replaceResult.Run.ErrorCode == "MM2-E-STRING-BUDGET",
                "replace default string budget");
            Assert(replaceResult.Host.Trace.Count == 0, "oversized replace produced effect");

            string large = new string('x', 600_000);
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("string.large", "1", "value", "large_string",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From(large)),
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = Compile(
                "local value = format(\"{0}{0}\", large_string())\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var formatResult = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(formatResult.Status == MacroRunStatus.BudgetExceeded
                && formatResult.ErrorCode == "MM2-E-STRING-BUDGET",
                "format default string budget");
            Assert(host.Trace.Count == 0, "oversized format produced log effect");

            var joinRegistry = new CommandRegistry();
            var largeArray = MacroValue.FromArray(new[] {
                MacroValue.From(large), MacroValue.From(large)
            });
            joinRegistry.Register(new CommandDescriptor("string.large", "1", "array",
                "large_string_array", CommandKind.Function, 0, 0, "",
                (a, t) => Task.FromResult(largeArray),
                resultKind: MacroValueKind.Array, hasEffects: false));
            var joinCompiled = Compile(
                "local value = join(large_string_array(), \"\")\nlog \"bad\"\n",
                joinRegistry);
            var joinHost = new RecordingHost();
            var joinResult = await new MacroRuntime().RunAsync(
                joinCompiled, joinRegistry, joinHost);
            Assert(joinResult.Status == MacroRunStatus.BudgetExceeded
                && joinResult.ErrorCode == "MM2-E-STRING-BUDGET",
                "join default string budget");
            Assert(joinHost.Trace.Count == 0, "oversized join produced log effect");
        });

        await check("string result also observes lower per-run string budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile(
                "local value = replace(\"aa\", \"a\", \"bb\")\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxStringBytes: 3);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-STRING-BUDGET",
                "lower string budget");
            Assert(host.Trace.Count == 0, "lower-budget string produced effect");
        });

        await check("external function overrides extension string builtin without signature leakage", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy.string", "1", "replace", "replace",
                CommandKind.Function, 1, 1, "", (a, t) =>
                    Task.FromResult(MacroValue.From("provider:" + a[0].AsNumber().ToString("R",
                        System.Globalization.CultureInfo.InvariantCulture))),
                argumentTypes: new[] { MacroValueKind.Number },
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = Compile("log replace(7)\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:provider:7" }),
                "provider string-name precedence");
        });

        await check("user procedure overrides extension string builtin", async () =>
        {
            var result = await Execute("""
                log replace("x")
                proc replace(value) {
                    return value + ":proc"
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:x:proc" }),
                "user proc string-name precedence");
        });

        await check("string builtins observe cancellation and step budget", async () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await Execute("log replace(\"a\", \"a\", \"b\")\n",
                cancellationToken: cts.Token);
            Assert(cancelled.Run.Status == MacroRunStatus.Cancelled
                && cancelled.Run.ErrorCode == "MM2-E-CANCELLED",
                "string pre-cancellation");

            var registry = new CommandRegistry();
            var compiled = Compile(
                "local x = replace(\"a\", \"a\", \"b\")\nlog x\n", registry);
            var host = new RecordingHost();
            var budgeted = await new MacroRuntime().RunAsync(compiled, registry, host,
                stepLimit: 1);
            Assert(budgeted.Status == MacroRunStatus.BudgetExceeded
                && budgeted.ErrorCode == "MM2-E-BUDGET",
                "string call step budget");
            Assert(host.Trace.Count == 0, "budgeted string produced effect");
        });
    }

    private static async Task<(MacroRunResult Run, RecordingHost Host)> Execute(string source,
        CancellationToken cancellationToken = default)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host,
            cancellationToken: cancellationToken);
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
