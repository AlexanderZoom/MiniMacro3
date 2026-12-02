using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class UnicodeEscapeLocationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Escaped supplementary pair and raw Unicode have identical effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiler = new MacroCompiler();
            var escaped = compiler.Compile("log '\\uD83D\\uDE00'\n", registry);
            var raw = compiler.Compile("log '😀'\n", registry);
            Assert(escaped.Success && raw.Success, "valid Unicode forms compile");
            var first = new RecordingHost();
            var second = new RecordingHost();
            var runtime = new MacroRuntime();
            var resultA = await runtime.RunAsync(escaped.Program!, registry, first);
            var resultB = await runtime.RunAsync(raw.Program!, registry, second);
            Assert(resultA.Status == MacroRunStatus.Completed && resultB.Status == MacroRunStatus.Completed
                && first.Trace.SequenceEqual(second.Trace)
                && first.Trace.SequenceEqual(new[] { "LOG:😀" }), "same decoded value");
        });
        await check("Orphan Unicode escape diagnostics point to original backslash", () =>
        {
            AssertLocated("log '\\uD800'\n", 6, 6);
            AssertLocated("log '\\uDC00'\n", 6, 6);
            AssertLocated("log '\\uD800A'\n", 6, 6);
            AssertLocated("log '\\uD800\\uD800'\n", 6, 6);
            return Task.CompletedTask;
        });
        await check("Malformed escape points to backslash after mixed line endings", () =>
        {
            const string prefix = "log 'valid'\r\nlog '😀'\rlog '";
            var result = new MacroCompiler().Compile(prefix + "\\uZZZZ'\n", new CommandRegistry(), "escape.mm2");
            Assert(!result.Success && result.Program == null, "malformed Unicode escape blocked");
            var span = result.Diagnostics.Single(d => d.Code == "MM2-E-STRING").Span;
            Assert(span.File == "escape.mm2" && span.Line == 3 && span.Column == 6
                && span.Offset == prefix.Length, "precise escape location");
            var unknown = new MacroCompiler().Compile(prefix + "\\q'\n", new CommandRegistry());
            Assert(unknown.Diagnostics.Any(d => d.Code == "MM2-E-STRING"
                && d.Span.Line == 3 && d.Span.Column == 6), "unknown escape location");
            return Task.CompletedTask;
        });
        await check("Invalid escaped surrogate recovers without phantom statements", () =>
        {
            var lexer = new Lexer("log 'before'\nlog '\\uD800'\nlog 'after'\n", "recover.mm2");
            var tokens = lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-STRING"
                && lexer.Diagnostics[0].Span.Line == 2 && lexer.Diagnostics[0].Span.Column == 6,
                "one located string error");
            var literals = tokens.Where(t => t.Kind == TokenKind.String).ToArray();
            Assert(literals.Length == 2 && Equals(literals[0].Literal, "before")
                && Equals(literals[1].Literal, "after"),
                "lexer resumed at next valid statement");
            return Task.CompletedTask;
        });
    }

    private static void AssertLocated(string source, int column, int length)
    {
        var result = new MacroCompiler().Compile(source, new CommandRegistry(), "surrogate.mm2");
        Assert(!result.Success && result.Program == null, "invalid surrogate cannot execute");
        var diagnostic = result.Diagnostics.Single(d => d.Code == "MM2-E-STRING");
        Assert(diagnostic.Span.File == "surrogate.mm2" && diagnostic.Span.Line == 1
            && diagnostic.Span.Column == column && diagnostic.Span.Length == length,
            "original escape span");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
