using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RegexFunctionTests
{
    private const int RegexLimit = 4096;

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("regex match extract and literal replace have explicit semantics", async () =>
        {
            var result = await Execute("""
                log text(regex_match("a12b", "[0-9]+"))
                log text(regex_match("abc", "[0-9]+"))
                log regex_extract("a12b34", "[0-9]+")
                log regex_extract("abc", "[0-9]+")
                log regex_replace("a1b2", "[0-9]", "$1")
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "regex basic status");
            Assert(result.Host.Trace.SequenceEqual(new[] {
                "LOG:true", "LOG:false", "LOG:12", "LOG:", "LOG:a$1b$1"
            }), "regex basic trace: " + string.Join(",", result.Host.Trace));
        });

        await check("regex empty pattern behavior is deterministic", async () =>
        {
            var result = await Execute("""
                log text(regex_match("abc", ""))
                log regex_extract("abc", "")
                log regex_replace("ab", "", "-")
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] {
                    "LOG:true", "LOG:", "LOG:-a-b-"
                }), "regex empty pattern semantics");
        });

        await check("regex is case-sensitive culture-invariant unless pattern opts in", async () =>
        {
            var result = await Execute("""
                log text(regex_match("Äpfel", "^ä"))
                log text(regex_match("Äpfel", "(?i)^ä"))
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:false", "LOG:true" }),
                "regex case semantics");
        });

        await check("invalid regex is a catchable data fault with stable code", async () =>
        {
            var result = await Execute("""
                try {
                    local value = regex_match("x", "[")
                    log "bad"
                } catch (code, message) {
                    log code
                    log text(startswith(message, "Invalid regular expression"))
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] {
                    "LOG:MM2-E-REGEX", "LOG:true"
                }), "invalid regex catch contract");
        });

        await check("regex pattern size limit is a noncatchable budget fault", async () =>
        {
            string pattern = new string('a', RegexLimit + 1);
            var result = await Execute(
                "try {\nlocal value = regex_match(\"\", \"" + pattern
                + "\")\n} catch { log \"caught\" }\nlog \"bad\"\n");
            Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                && result.Run.ErrorCode == "MM2-E-REGEX-BUDGET",
                "regex pattern budget status");
            Assert(result.Host.Trace.Count == 0, "regex budget was catchable");
        });

        await check("regex catastrophic backtracking is timeout-bounded and noncatchable", async () =>
        {
            string input = new string('a', 30_000) + "!";
            foreach (string call in new[] {
                "regex_match(\"" + input + "\", \"^(a+)+$\")",
                "regex_replace(\"" + input + "\", \"^(a+)+$\", \"x\")"
            })
            {
                var result = await Execute(
                    "try {\nlocal value = " + call
                    + "\n} catch { log \"caught\" }\nlog \"bad\"\n");
                Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                    && result.Run.ErrorCode == "MM2-E-REGEX-TIMEOUT",
                    "regex timeout status: " + result.Run.ErrorCode);
                Assert(result.Host.Trace.Count == 0, "regex timeout was catchable");
            }
        });

        await check("regex replace limits number of matches before unbounded work", async () =>
        {
            string input = new string('a', RegexLimit + 1);
            var result = await Execute(
                "local value = regex_replace(\"" + input + "\", \"a\", \"b\")\n"
                + "log \"bad\"\n");
            Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                && result.Run.ErrorCode == "MM2-E-REGEX-BUDGET",
                "regex replacement match budget");
            Assert(result.Host.Trace.Count == 0, "regex match budget produced effect");
        });

        await check("regex replace enforces string output budget", async () =>
        {
            string input = new string('a', 1000);
            string replacement = new string('b', 2000);
            var result = await Execute(
                "local value = regex_replace(\"" + input + "\", \"a\", \""
                + replacement + "\")\nlog \"bad\"\n");
            Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                && result.Run.ErrorCode == "MM2-E-STRING-BUDGET",
                "regex replacement output budget");
            Assert(result.Host.Trace.Count == 0, "regex output budget produced effect");
        });

        await check("regex functions reject wrong types and arity at compile time", () =>
        {
            foreach (string source in new[] {
                "log text(regex_match(1, \"a\"))\n",
                "log regex_extract(\"a\")\n",
                "log regex_replace(\"a\", \"a\")\n",
                "log regex_replace(\"a\", \"a\", \"b\", \"c\")\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null,
                    "invalid regex call compiled");
                Assert(result.Diagnostics.Any(d =>
                    d.Code == "MM2-E-BUILTIN-TYPE" || d.Code == "MM2-E-ARGCOUNT"),
                    "invalid regex diagnostic");
            }
            return Task.CompletedTask;
        });

        await check("external function overrides extension regex builtin without type leakage", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy.regex", "1", "match", "regex_match",
                CommandKind.Function, 1, 1, "", (a, t) =>
                    Task.FromResult(MacroValue.From(a[0].AsNumber() == 7)),
                argumentTypes: new[] { MacroValueKind.Number },
                resultKind: MacroValueKind.Bool, hasEffects: false));
            var compiled = Compile("log text(regex_match(7))\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:true" }),
                "provider regex-name precedence");
        });

        await check("user procedure overrides extension regex builtin", async () =>
        {
            var result = await Execute("""
                log regex_extract("x")
                proc regex_extract(value) {
                    return value + ":proc"
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:x:proc" }),
                "user proc regex-name precedence");
        });

        await check("regex builtins observe cancellation and step budget", async () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await Execute(
                "log text(regex_match(\"abc\", \"a\"))\n",
                cancellationToken: cts.Token);
            Assert(cancelled.Run.Status == MacroRunStatus.Cancelled
                && cancelled.Run.ErrorCode == "MM2-E-CANCELLED",
                "regex pre-cancellation");

            var registry = new CommandRegistry();
            var compiled = Compile(
                "local x = regex_match(\"abc\", \"a\")\nlog text(x)\n", registry);
            var host = new RecordingHost();
            var budgeted = await new MacroRuntime().RunAsync(compiled, registry, host,
                stepLimit: 1);
            Assert(budgeted.Status == MacroRunStatus.BudgetExceeded
                && budgeted.ErrorCode == "MM2-E-BUDGET",
                "regex call step budget");
            Assert(host.Trace.Count == 0, "budgeted regex produced effect");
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
