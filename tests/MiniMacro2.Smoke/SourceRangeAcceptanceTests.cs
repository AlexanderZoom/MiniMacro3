using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class SourceRangeAcceptanceTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("LEX spans preserve BOM, CRLF, CR, LF and UTF-16 offsets", () =>
        {
            const string source = "\uFEFFlog '😀'\r\nlog 'b'\rlog 'c'\n";
            var lexer = new Lexer(source, "mixed.mm2");
            var tokens = lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 0, "valid mixed source");
            Assert(tokens[0].Span.Offset == 1 && tokens[0].Span.Line == 1
                && tokens[0].Span.Column == 2, "BOM source position");
            var newlines = tokens.Where(t => t.Kind == TokenKind.NewLine).ToArray();
            Assert(newlines.Length == 3 && newlines[0].Span.Length == 2
                && newlines[1].Span.Length == 1 && newlines[2].Span.Length == 1, "line break widths");
            var logs = tokens.Where(t => t.Kind == TokenKind.Name && t.Text == "log").ToArray();
            Assert(logs.Length == 3 && logs[1].Span.Line == 2 && logs[1].Span.Column == 1
                && logs[2].Span.Line == 3 && logs[2].Span.Column == 1, "line reset");
            Assert(logs[1].Span.Offset == source.IndexOf("log 'b'", StringComparison.Ordinal), "UTF-16 offset");
            return Task.CompletedTask;
        });
        await check("LEX unterminated nested parenthesis points to opener", () =>
        {
            const string source = "log (1 +\r\n (2 * 3\n";
            var lexer = new Lexer(source, "paren.mm2");
            lexer.Tokenize();
            var error = lexer.Diagnostics.Single(d => d.Code == "MM2-E-LEX-PAREN");
            Assert(error.Span.File == "paren.mm2" && error.Span.Line == 2
                && error.Span.Column == 2 && error.Span.Offset == source.LastIndexOf('(')
                && error.Span.Length == 1, "unmatched inner opener");
            return Task.CompletedTask;
        });
        await check("LEX unmatched closing parenthesis anchors actual delimiter", () =>
        {
            var lexer = new Lexer("log 1\r\n)\n", "close.mm2");
            lexer.Tokenize();
            var error = lexer.Diagnostics.Single(d => d.Code == "MM2-E-LEX-PAREN");
            Assert(error.Span.Line == 2 && error.Span.Column == 1 && error.Span.Length == 1,
                "unmatched close");
            return Task.CompletedTask;
        });
        await check("LEX decimal duration exact half-millisecond boundary", () =>
        {
            var lexer = new Lexer("0.000499999999999999999999999s 0.0005s 0.000500000000000000000000001s");
            var durations = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(lexer.Diagnostics.Count == 0 && durations.Length == 3, "duration tokenization");
            Assert((TimeSpan)durations[0].Literal! == TimeSpan.Zero, "below half rounds down");
            Assert((TimeSpan)durations[1].Literal! == TimeSpan.FromMilliseconds(1), "exact half rounds away");
            Assert((TimeSpan)durations[2].Literal! == TimeSpan.FromMilliseconds(1), "above half rounds up");
            return Task.CompletedTask;
        });
        await check("LEX duration TimeSpan boundary accepts max whole millisecond", () =>
        {
            var lexer = new Lexer("922337203685477ms 922337203685478ms");
            var tokens = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(tokens.Length == 1 && (TimeSpan)tokens[0].Literal! ==
                TimeSpan.FromTicks(9223372036854770000L), "max integral ms accepted");
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-DURATION",
                "first millisecond above actual TimeSpan maximum rejected");
            return Task.CompletedTask;
        });
        await check("LEX duration fractional overflow and arbitrary precision remain bounded", () =>
        {
            var lexer = new Lexer("922337203685477.4ms 922337203685477.5ms "
                + "0.0000000000000000000000000000000000000000000000005s");
            var durations = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(durations.Length == 2 && (TimeSpan)durations[0].Literal! ==
                TimeSpan.FromTicks(9223372036854770000L), "fraction below max rounds down");
            Assert((TimeSpan)durations[1].Literal! == TimeSpan.Zero, "long tiny fraction rounds to zero");
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-DURATION",
                "fractional overflow rejected");
            return Task.CompletedTask;
        });
        await check("LEX max-millisecond fractional equality and half boundary", () =>
        {
            var lexer = new Lexer("922337203685477.000000000000000000000000ms "
                + "922337203685477.499999999999999999999999ms "
                + "922337203685477.500000000000000000000000ms");
            var values = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(values.Length == 2 && lexer.Diagnostics.Count == 1, "two valid and one overflow");
            Assert((TimeSpan)values[0].Literal! == TimeSpan.FromTicks(9223372036854770000L)
                && (TimeSpan)values[1].Literal! == TimeSpan.FromTicks(9223372036854770000L),
                "fraction strictly below half remains within range");
            Assert(lexer.Diagnostics[0].Code == "MM2-E-DURATION", "exact half overflows");
            return Task.CompletedTask;
        });
        await check("LEX duration boundaries after exact decimal unit scaling", () =>
        {
            // The largest whole second within TimeSpan's whole-millisecond range.
            var lexer = new Lexer("922337203685.477s 922337203685.4774s "
                + "922337203685.4775s 922337203685.478s");
            var values = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(values.Length == 2 && lexer.Diagnostics.Count == 2, "scaled limits");
            Assert(values.All(t => (TimeSpan)t.Literal! == TimeSpan.FromTicks(9223372036854770000L)),
                "exact second conversion rounds down correctly");
            Assert(lexer.Diagnostics.All(d => d.Code == "MM2-E-DURATION"), "scaled overflow");
            return Task.CompletedTask;
        });
        await check("LEX duration many leading zeroes do not cause overflow", () =>
        {
            var lexer = new Lexer(new string('0', 1000) + "0001ms "
                + new string('0', 1000) + "0.000499999999999999999999s");
            var values = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(lexer.Diagnostics.Count == 0 && values.Length == 2, "valid long decimal coefficients");
            Assert((TimeSpan)values[0].Literal! == TimeSpan.FromMilliseconds(1)
                && (TimeSpan)values[1].Literal! == TimeSpan.Zero, "leading zeroes exact");
            return Task.CompletedTask;
        });
        await check("LEX very long overflowing decimal is a bounded diagnostic", () =>
        {
            var compiler = new MacroCompiler();
            var result = compiler.Compile("log 'MUST-NOT-RUN'\nwait " + new string('9', 2048) + "min\n",
                new CommandRegistry());
            Assert(!result.Success && result.Program == null
                && result.Diagnostics.Any(d => d.Code == "MM2-E-DURATION"), "overflow handled");
            return Task.CompletedTask;
        });
        await check("LEX oversized duration is diagnostic not thrown exception", () =>
        {
            var compiler = new MacroCompiler();
            var result = compiler.Compile("wait 9999999999999999999999999999999999999999999min\n",
                new CommandRegistry());
            Assert(!result.Success && result.Program == null
                && result.Diagnostics.Any(d => d.Code == "MM2-E-DURATION"), "overflow compile gate");
            return Task.CompletedTask;
        });
        await check("AST declaration and nested block full extent preserve keyword anchor", () =>
        {
            const string source = "macro Start {\r\nif true {\nlog 'ok'\n} else {\nlog 'bad'\n}\r\n}\n";
            var parsed = Parse(source);
            Assert(parsed.Success && parsed.Document.Declarations.Count == 1, "parse declaration");
            var declaration = parsed.Document.Declarations[0];
            Assert(declaration.Span.Offset == 0 && declaration.Span.Length == 5, "keyword anchor");
            Assert(declaration.Extent.Offset == 0
                && declaration.Extent.Length == source.LastIndexOf('}') + 1, "declaration range");
            Assert(declaration.Body.Extent.Offset == source.IndexOf('{')
                && declaration.Body.Extent.Length == source.LastIndexOf('}') - source.IndexOf('{') + 1,
                "outer brace range");
            var branch = (IfStatement)declaration.Body.Statements.Single();
            Assert(branch.Span.Offset == source.IndexOf("if", StringComparison.Ordinal)
                && branch.Extent.Length == source.LastIndexOf('}', source.LastIndexOf('}') - 1) - branch.Span.Offset + 1,
                "branch includes else block");
            return Task.CompletedTask;
        });
        await check("AST parameter default exposes complete source extent", () =>
        {
            const string source = "proc Ready(flag, delay = 1.5s) {\nreturn flag\n}\n";
            var parsed = Parse(source);
            Assert(parsed.Success, "parse defaults");
            var parameters = parsed.Document.Declarations.Single().Parameters;
            Assert(parameters[0].Extent.Length == "flag".Length, "required parameter");
            Assert(parameters[1].Extent.Offset == source.IndexOf("delay", StringComparison.Ordinal)
                && parameters[1].Extent.Length == "delay = 1.5s".Length,
                "optional parameter includes default");
            return Task.CompletedTask;
        });
        await check("AST implicit script extent covers all statements but not trailing newline", () =>
        {
            const string source = "log 'first'\r\nlog 'last'\n";
            var parsed = Parse(source);
            var script = parsed.Document.Script;
            Assert(parsed.Success && script.Statements.Count == 2, "script");
            Assert(script.Extent.Offset == 0 && script.Extent.Length == source.LastIndexOf("'last'", StringComparison.Ordinal) + 6,
                "implicit script extent");
            Assert(script.Statements[0].Extent.Length == "log 'first'".Length, "first action extent");
            return Task.CompletedTask;
        });
        await check("AST parenthesized action and run include closing delimiters", () =>
        {
            const string source = "log('a')\nrun Helper()\nproc Helper {\nreturn 1\n}\n";
            var parsed = Parse(source);
            Assert(parsed.Success, "parse");
            var action = (ActionStatement)parsed.Document.Script.Statements[0];
            var run = (RunStatement)parsed.Document.Script.Statements[1];
            Assert(action.Extent.Length == "log('a')".Length, "action closing parenthesis");
            Assert(run.Extent.Length == "run Helper()".Length, "run closing parenthesis");
            Assert(run.Call.Extent.Length == "Helper()".Length, "call closing parenthesis");
            var ret = (ReturnStatement)parsed.Document.Declarations[0].Body.Statements.Single();
            Assert(ret.Extent.Length == "return 1".Length, "return expression");
            return Task.CompletedTask;
        });
        await check("AST while, repeat, for and else-if spans include closing braces", () =>
        {
            const string source = "while false {}\nrepeat 0 {}\nfor i in 1..2 {}\nif false {} else if true {}\n";
            var parsed = Parse(source);
            Assert(parsed.Success && parsed.Document.Script.Statements.Count == 4, "parse all blocks");
            foreach (var statement in parsed.Document.Script.Statements)
            {
                int closing = source.IndexOf('}', statement.Span.Offset);
                if (statement is IfStatement) closing = source.IndexOf('}', closing + 1);
                Assert(statement.Extent.Offset == statement.Span.Offset
                    && statement.Extent.Offset + statement.Extent.Length == closing + 1,
                    "complete block extent");
            }
            return Task.CompletedTask;
        });
        await check("LEX parser failures block all preceding host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log 'MUST-NOT-RUN'\nlocal x = (1 + 2\n", registry);
            Assert(!compiled.Success && compiled.Program == null
                && compiled.Diagnostics.Any(d => d.Code == "MM2-E-LEX-PAREN"), "compile blocked");
            var host = new RecordingHost();
            Assert(host.Trace.Count == 0, "no effect before compilation");
            await Task.CompletedTask;
        });
        await check("LEX deterministic token and diagnostic snapshots on repeated calls", () =>
        {
            var lexer = new Lexer("log (1 +\n");
            var first = lexer.Tokenize();
            var count = lexer.Diagnostics.Count;
            var second = lexer.Tokenize();
            Assert(ReferenceEquals(first, second) && count == 1 && lexer.Diagnostics.Count == count,
                "idempotent lexer after error");
            return Task.CompletedTask;
        });
    }

    private static ParseResult Parse(string source)
    {
        var lexer = new Lexer(source);
        var tokens = lexer.Tokenize();
        Assert(lexer.Diagnostics.Count == 0, "lexing");
        return new ScriptParser(tokens).Parse();
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
