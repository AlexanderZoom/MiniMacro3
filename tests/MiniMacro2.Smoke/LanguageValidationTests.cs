using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class LanguageValidationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Duration tokens and half-away rounding", () =>
        {
            var lexer = new Lexer("0ms 1.5s 1min 0.0005s");
            var tokens = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Assert(lexer.Diagnostics.Count == 0 && tokens.Length == 4, "duration lexing");
            Assert(tokens[0].Literal is TimeSpan zero && zero == TimeSpan.Zero, "zero");
            Assert(tokens[1].Literal is TimeSpan seconds && seconds.TotalMilliseconds == 1500, "seconds");
            Assert(tokens[2].Literal is TimeSpan minute && minute.TotalMilliseconds == 60000, "minute");
            Assert(tokens[3].Literal is TimeSpan rounded && rounded.TotalMilliseconds == 1, "half away");
            return Task.CompletedTask;
        });
        await check("Duration unknown suffix and overflow rejected", () =>
        {
            Reject("wait 3hours\n", "MM2-E-DURATION");
            Reject("wait 99999999999999999999999999999999999999999999min\n", "MM2-E-DURATION");
            return Task.CompletedTask;
        });
        await check("Comments are not parsed inside strings", async () =>
        {
            await Trace("# comment\r\nlog '#literal // text' // trailing\rlog \"// #literal\" # trailing\n",
                "LOG:#literal // text", "LOG:// #literal");
        });
        await check("ASCII identifiers are case sensitive", async () =>
        {
            await Trace("local Score_2 = 1\nlocal score_2 = 2\nlog text(Score_2 + score_2)\n", "LOG:3");
            Reject("local café = 1\n", "MM2-E-LEX");
            Reject("local 1bad = 2\n", "MM2-E-PARSE");
        });
        await check("Lexer invalid character has source line and column", () =>
        {
            var invalid = Compile("log \"okay\"\r\n@\n", "invalid.mm2");
            var error = invalid.Diagnostics.Single(d => d.Code == "MM2-E-LEX");
            Assert(error.Span.File == "invalid.mm2" && error.Span.Line == 2
                && error.Span.Column == 1 && error.Span.Length == 1, "invalid token span");
            return Task.CompletedTask;
        });
        await check("Parenthesized multiline expression and CRLF", async () =>
        {
            await Trace("local x = (1 +\r\n  2 * 3)\rlog text(x)\n", "LOG:7");
            Reject("log \"first\"; log \"second\"\n", "MM2-E-LEX");
        });
        await check("Range token precedes decimal parsing", async () =>
        {
            await Trace("for i in 1..3 {\nlog text(i)\n}\n", "LOG:1", "LOG:2", "LOG:3");
        });
        await check("Operator precedence and left associativity", async () =>
        {
            await Trace(Fixture("expression_precedence_valid.mm2"), "LOG:5", "LOG:14", "LOG:20");
        });
        await check("Comparison chains rejected with precise second operator", () =>
        {
            string script = "local x = 1 < 2 < 3\n";
            var compiled = Compile(script, "chain.mm2");
            var error = compiled.Diagnostics.Single(d => d.Code == "MM2-E-COMPARE-CHAIN");
            Assert(!compiled.Success && compiled.Program == null, "chain blocked");
            Assert(error.Span.File == "chain.mm2" && error.Span.Line == 1
                && error.Span.Column == script.LastIndexOf('<') + 1, "second comparison span");
            Reject("local x = 1 == 2 == 3\n", "MM2-E-COMPARE-CHAIN");
            Reject(Fixture("comparison_chain_invalid.mm2"), "MM2-E-COMPARE-CHAIN");
            return Task.CompletedTask;
        });
        await check("Independent comparisons joined by and remain legal", async () =>
        {
            await Trace("if 1 < 2 and 2 < 3 {\nlog \"valid\"\n}\n", "LOG:valid");
            await Trace("if (1 < 2) == true {\nlog \"equal\"\n}\n", "LOG:equal");
        });
        await check("Parser recovers multiple bad top-level lines", () =>
        {
            var parsed = Parse(Fixture("parser_recovery_invalid.mm2"));
            Assert(parsed.Diagnostics.Count == 2, "two independent syntax errors");
            Assert(parsed.Document.Script.Statements.Count == 1, "later statement preserved");
            Assert(parsed.Document.Script.Statements[0] is ActionStatement, "later action");
            return Task.CompletedTask;
        });
        await check("Nested recovery preserves owning closing brace", () =>
        {
            var parsed = Parse("if true {\nlocal x = }\nlog \"after\"\n");
            Assert(parsed.Diagnostics.Count == 1, "one nested syntax error");
            Assert(parsed.Document.Script.Statements.Count == 2, "top-level action survived");
            Assert(parsed.Document.Script.Statements[0] is IfStatement, "if survives");
            Assert(parsed.Document.Script.Statements[1] is ActionStatement, "following action survives");
            return Task.CompletedTask;
        });
        await check("Top-level stray brace is consumed for progress", () =>
        {
            var parsed = Parse("}\nlog \"after\"\n");
            Assert(parsed.Diagnostics.Count == 1, "stray brace diagnostic");
            Assert(parsed.Document.Script.Statements.Count == 1, "subsequent action parsed");
            return Task.CompletedTask;
        });
        await check("Signed numeric literal defaults execute", async () =>
        {
            await Trace("proc Minus(value = -2) {\nreturn value\n}\nlog text(Minus())\n", "LOG:-2");
            Reject("proc Bad(value = 1 + 2) {\nreturn value\n}\n", "MM2-E-PARAM-DEFAULT");
            Reject("proc Bad(value = -1s) {\nreturn value\n}\n", "MM2-E-PARAM-DEFAULT");
        });
        await check("Required parameter after default rejected", () =>
        {
            Reject("proc Bad(a = 1, b) {\nreturn b\n}\n", "MM2-E-PARAM-ORDER");
            return Task.CompletedTask;
        });
        await check("Binary arithmetic mismatches rejected before host effects", () =>
        {
            foreach (string expr in new[] { "1 + true", "\"x\" + 1", "1 * \"x\"", "1 / 1s",
                "true - false", "1s + 1", "1 < 1s", "\"x\" < \"y\"", "true == 1" })
                Reject("log \"before\"\nlocal result = " + expr + "\n", "MM2-E-BINARY-TYPE");
            return Task.CompletedTask;
        });
        await check("Binary boolean mismatches preserve stable diagnostic", () =>
        {
            Reject("local x = true or 1\n", "MM2-E-BOOL-TYPE");
            Reject("local x = false and \"x\"\n", "MM2-E-BOOL-TYPE");
            return Task.CompletedTask;
        });
        await check("Valid numeric, string and duration operations", async () =>
        {
            await Trace("log text(3 * 4 + 2)\nlog \"a\" + \"b\"\nlog text(1s + 500ms)\n",
                "LOG:14", "LOG:ab", "LOG:1500ms");
        });
        await check("Equality compares matching number, string and duration types", async () =>
        {
            await Trace("log text(2 == 2)\nlog text(\"A\" != \"a\")\n"
                + "log text(1000ms == 1s)\nlog text(2s > 1s)\n",
                "LOG:true", "LOG:true", "LOG:true", "LOG:true");
        });
        await check("Built-in signatures reject known invalid types", () =>
        {
            foreach (string expr in new[] { "number(2)", "length(true)", "upper(1)",
                "contains(\"x\", 2)", "min(\"x\", 2)", "round(false)", "random(1, \"x\")" })
                Reject("log \"before\"\nlocal result = " + expr + "\n", "MM2-E-BUILTIN-TYPE");
            return Task.CompletedTask;
        });
        await check("Well-typed built-in functions still execute", async () =>
        {
            await Trace("log text(number(\"42\") + abs(-2))\nlog upper(\"ok\")\n"
                + "log text(length(\"abcd\"))\nlog text(contains(\"abc\", \"b\"))\n",
                "LOG:44", "LOG:OK", "LOG:4", "LOG:true");
        });
        await check("Unknown parameter types remain runtime-checked", () =>
        {
            var result = Compile("proc F(value) {\nreturn min(value, 2)\n}\n");
            Assert(result.Success, "conservative type inference");
            return Task.CompletedTask;
        });
        await check("Independent semantic errors have source spans", () =>
        {
            var result = Compile("log \"safe\"\nlocal x = 1 + true\nlocal y = abs(\"bad\")\n", "types.mm2");
            Assert(!result.Success && result.Program == null, "compile gate");
            var binary = result.Diagnostics.Single(d => d.Code == "MM2-E-BINARY-TYPE");
            var builtin = result.Diagnostics.Single(d => d.Code == "MM2-E-BUILTIN-TYPE");
            Assert(binary.Span.File == "types.mm2" && binary.Span.Line == 2
                && binary.Span.Column == 13, "operator span");
            Assert(builtin.Span.Line == 3 && builtin.Span.Column > 1, "argument span");
            return Task.CompletedTask;
        });
        await check("Unicode escape pairs decode and unpaired surrogates fail", async () =>
        {
            await Trace("log \"\\uD83D\\uDE00\"\n", "LOG:😀");
            Reject("log \"\\uD83D\"\n", "MM2-E-STRING");
            Reject("log \"\\u00G1\"\n", "MM2-E-STRING");
        });
    }

    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static CompilationResult Compile(string source, string file = "<memory>")
        => new MacroCompiler().Compile(source, new CommandRegistry(), file);

    private static ParseResult Parse(string source)
        => new ScriptParser(new Lexer(source).Tokenize()).Parse();

    private static void Reject(string source, string expectedCode)
    {
        var compiled = Compile(source);
        Assert(!compiled.Success && compiled.Program == null, "invalid script compiled");
        Assert(compiled.Diagnostics.Any(d => d.Code == expectedCode),
            "missing " + expectedCode + ": " + string.Join("; ", compiled.Diagnostics));
    }

    private static async Task Trace(string source, params string[] expected)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join("; ", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Assert(result.Status == MacroRunStatus.Completed, "run: " + result.ErrorCode);
        Assert(host.Trace.SequenceEqual(expected), "trace: " + string.Join("; ", host.Trace));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
