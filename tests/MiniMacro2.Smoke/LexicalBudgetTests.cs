using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>
/// Compiler input-budget regressions: one oversized token must never evade the
/// aggregate token-count limit or allocate an unbounded decoded literal.
/// </summary>
internal static class LexicalBudgetTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Reject(string source, string diagnostic)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry(), "literal-budget.mm2");
        Require(!compiled.Success && compiled.Program == null &&
            compiled.Diagnostics.Count == 1 && compiled.Diagnostics[0].Code == diagnostic,
            "compiler rejects oversized input with " + diagnostic);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Lexer accepts identifier exactly at bounded length", () =>
        {
            var identifier = new string('a', 4096);
            var lexer = new Lexer(identifier + " = 1\n");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && tokens[0].Text == identifier &&
                tokens[0].Kind == TokenKind.Name, "identifier boundary allowed");
            return Task.CompletedTask;
        });
        await check("Lexer rejects oversized identifier and resumes at next statement", () =>
        {
            var lexer = new Lexer(new string('a', 4097) + "\nlog 'ok'\n", "id.mm2");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 &&
                lexer.Diagnostics[0].Code == "MM2-E-IDENTIFIER-BUDGET" &&
                lexer.Diagnostics[0].Span.File == "id.mm2" &&
                lexer.Diagnostics[0].Span.Line == 1 &&
                tokens.Any(t => t.Kind == TokenKind.Name && t.Text == "log" && t.Span.Line == 2),
                "oversized identifier emits one diagnostic and preserves recovery");
            return Task.CompletedTask;
        });
        await check("Compiler rejects oversized identifier before runtime host effects", () =>
        {
            Reject("local " + new string('a', 4097) + " = 1\nlog 'blocked'\n",
                "MM2-E-IDENTIFIER-BUDGET");
            return Task.CompletedTask;
        });
        await check("Lexer accepts exactly 4096 numeric source digits", () =>
        {
            var lexer = new Lexer(new string('0', 4096) + "\n");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && tokens[0].Kind == TokenKind.Number &&
                tokens[0].Text.Length == 4096, "numeric boundary allowed");
            return Task.CompletedTask;
        });
        await check("Lexer rejects oversized numeric coefficient without parsing it", () =>
        {
            var lexer = new Lexer(new string('0', 4097) + "\nlog 'ok'\n", "num.mm2");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 &&
                lexer.Diagnostics[0].Code == "MM2-E-LITERAL-BUDGET" &&
                tokens.Any(t => t.Kind == TokenKind.Name && t.Text == "log" && t.Span.Line == 2),
                "large number rejected, next line preserved");
            return Task.CompletedTask;
        });
        await check("Oversized duration consumes unit without an overflow allocation", () =>
        {
            var lexer = new Lexer("wait " + new string('9', 4097) + "min\nlog 'ok'\n");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 &&
                lexer.Diagnostics[0].Code == "MM2-E-LITERAL-BUDGET" &&
                !tokens.Any(t => t.Kind == TokenKind.Name && t.Text == "min") &&
                tokens.Any(t => t.Kind == TokenKind.Name && t.Text == "log"),
                "duration suffix consumed and recovery unaffected");
            return Task.CompletedTask;
        });
        await check("Compiler rejects oversized duration before runtime host effects", () =>
        {
            Reject("wait " + new string('1', 4097) + "min\nlog 'blocked'\n",
                "MM2-E-LITERAL-BUDGET");
            return Task.CompletedTask;
        });
        await check("Lexer retains exact duration rounding below coefficient limit", () =>
        {
            var lexer = new Lexer(new string('0', 4092) + "0001ms");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && tokens[0].Kind == TokenKind.Duration &&
                (TimeSpan)tokens[0].Literal! == TimeSpan.FromMilliseconds(1),
                "valid long decimal coefficient remains exact");
            return Task.CompletedTask;
        });
        await check("Lexer accepts decoded string at 1048576 code units", () =>
        {
            var lexer = new Lexer("'" + new string('x', 1_048_576) + "'\n");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && tokens[0].Kind == TokenKind.String &&
                ((string)tokens[0].Literal!).Length == 1_048_576,
                "exact maximum decoded literal remains legal");
            return Task.CompletedTask;
        });
        await check("Lexer rejects oversized decoded string before copying full value", () =>
        {
            var lexer = new Lexer("'" + new string('x', 1_048_577) + "'\nlog 'ok'\n", "long.mm2");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 &&
                lexer.Diagnostics[0].Code == "MM2-E-LITERAL-BUDGET" &&
                lexer.Diagnostics[0].Span.File == "long.mm2" &&
                tokens.Any(t => t.Kind == TokenKind.Name && t.Text == "log" && t.Span.Line == 2),
                "oversized string emits a single bounded diagnostic, recovers on following line");
            return Task.CompletedTask;
        });
        await check("Escaped Unicode length counts decoded units not source bytes", () =>
        {
            var lexer = new Lexer("'a\\u0042'\n");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && (string)tokens[0].Literal! == "aB",
                "escape counted once in decoded buffer");
            return Task.CompletedTask;
        });
        await check("Public Lexer refuses oversized source before scanning comments", () =>
        {
            var lexer = new Lexer("#" + new string('x', 4 * 1024 * 1024), "huge.mm2");
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 &&
                lexer.Diagnostics[0].Code == "MM2-E-SOURCE-BUDGET" &&
                lexer.Diagnostics[0].Span.File == "huge.mm2" &&
                tokens.Count == 1 && tokens[0].Kind == TokenKind.Eof,
                "public lexer has a bounded source gate even without compiler");
            return Task.CompletedTask;
        });
        await check("Public Lexer permits source within overall code-unit limit", () =>
        {
            var lexer = new Lexer("#" + new string('x', 4 * 1024 * 1024 - 1));
            var tokens = lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 0 && tokens.Count == 1 &&
                tokens[0].Kind == TokenKind.Eof, "boundary source accepted without token growth");
            return Task.CompletedTask;
        });
        await check("Repeated lexer reads retain stable bounded diagnostics", () =>
        {
            var lexer = new Lexer(new string('a', 4097));
            var once = lexer.Tokenize();
            Require(ReferenceEquals(once, lexer.Tokenize()) && lexer.Diagnostics.Count == 1 &&
                once.Count == 1 && once[0].Kind == TokenKind.Eof,
                "no second large scan or duplicate diagnostic");
            return Task.CompletedTask;
        });
    }
}
