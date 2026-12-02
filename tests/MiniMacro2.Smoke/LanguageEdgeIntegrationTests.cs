using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>Crosses the lexical, semantic, runtime and host boundaries using pure mock IO.</summary>
internal static class LanguageEdgeIntegrationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("E2E exact duration half rounding reaches mocked host", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("wait 0.0005s\nwait 0.0004999999999s\nlog 'done'\n", registry);
            Assert(compiled.Success, "compile rounding");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(run.Status == MacroRunStatus.Completed && host.Elapsed == TimeSpan.FromMilliseconds(1)
                && host.WaitCount == 2 && host.Trace.SequenceEqual(new[] { "LOG:done" }),
                "exactly one millisecond requested across two waits");
        });
        await check("E2E rounded one millisecond obeys host requested-wait budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("wait 0.0005s\nlog 'bad'\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                maxRequestedWait: TimeSpan.FromTicks(1));
            Assert(run.Status == MacroRunStatus.BudgetExceeded && run.ErrorCode == "MM2-E-WAIT-BUDGET"
                && host.WaitCount == 0 && host.Trace.Count == 0, "pre-effect budget gate");
        });
        await check("E2E malformed duration aborts entire script before any host actions", () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(
                "log 'MUST-NOT-RUN'\nwait 922337203685478ms\n", registry, "edge.mm2");
            Assert(!compiled.Success && compiled.Program == null
                && compiled.Diagnostics.Any(d => d.Code == "MM2-E-DURATION" && d.Span.Line == 2),
                "overflow diagnostic on second line");
            return Task.CompletedTask;
        });
        await check("E2E max valid duration remains a typed duration without host execution", () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("local limit = 922337203685477ms\n", registry);
            Assert(compiled.Success, "valid TimeSpan boundary");
            var result = new MacroCompiler().Compile("local limit = 922337203685478ms\n", registry);
            Assert(!result.Success && result.Diagnostics.Any(d => d.Code == "MM2-E-DURATION"),
                "first impossible whole millisecond rejected");
            return Task.CompletedTask;
        });
        await check("E2E dead return after break is not used for static boolean inference", () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("if Value() { log 'bad' }\n"
                + "proc Value() { repeat 1 {\nbreak\nreturn true\n}\nreturn 3\n}\n", registry);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
                "number result rejects boolean condition");
            return Task.CompletedTask;
        });
        await check("E2E nested source spans survive CRLF and exact duration token", () =>
        {
            const string source = "macro Main {\r\nwait (1.5s)\r\n}\n";
            var lexer = new Lexer(source, "edge.mm2");
            var parser = new ScriptParser(lexer.Tokenize());
            var result = parser.Parse();
            Assert(lexer.Diagnostics.Count == 0 && result.Success, "parse");
            var declaration = result.Document.Declarations.Single();
            var wait = (ActionStatement)declaration.Body.Statements.Single();
            Assert(wait.Span.Line == 2 && wait.Span.Column == 1
                && wait.Extent.Offset + wait.Extent.Length == source.LastIndexOf(')') + 1
                && declaration.Extent.Offset + declaration.Extent.Length == source.LastIndexOf('}') + 1,
                "UTF-16 ranges and closing delimiters");
            return Task.CompletedTask;
        });
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
