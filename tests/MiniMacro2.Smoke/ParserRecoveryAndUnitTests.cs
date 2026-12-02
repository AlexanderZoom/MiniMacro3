using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class ParserRecoveryAndUnitTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await CheckExpressionExtentsAsync(check);
        await CheckLexerAndRecoveryAsync(check);
        await CheckNoValueSemanticsAsync(check);
    }

    private static async Task CheckExpressionExtentsAsync(Func<string, Func<Task>, Task> check)
    {
        await check("AST expression extent covers grouped unary binary and call", () =>
        {
            const string script = "local result = -(1 + 2) * abs(4)\n";
            var parsed = Parse(script);
            Assert(parsed.Success, "parse");
            var variable = (VariableStatement)parsed.Document.Script.Statements.Single();
            var product = (BinaryExpression)variable.Value;
            Assert(product.Span.Offset == script.IndexOf('*'), "operator anchor unchanged");
            Assert(product.Extent.Offset == script.IndexOf('-')
                && product.Extent.Length == script.IndexOf('\n') - script.IndexOf('-'), "full expression extent");
            var unary = (UnaryExpression)product.Left;
            Assert(unary.Extent.Offset == script.IndexOf('-')
                && unary.Extent.Length == script.IndexOf(')') - script.IndexOf('-') + 1,
                "unary and grouped operand extent");
            var call = (CallExpression)product.Right;
            Assert(call.Extent.Offset == script.IndexOf("abs(", StringComparison.Ordinal)
                && call.Extent.Length == "abs(4)".Length, "call includes closing paren");
            return Task.CompletedTask;
        });
        await check("Nested parenthesis extent retains all grouping", () =>
        {
            const string script = "local x = ((1 + 2))\n";
            var parsed = Parse(script);
            Assert(parsed.Success, "parse");
            var expression = ((VariableStatement)parsed.Document.Script.Statements.Single()).Value;
            Assert(expression.Extent.Offset == script.IndexOf('(')
                && expression.Extent.Length == "((1 + 2))".Length, "nested grouping");
            Assert(expression.Span.Offset == script.IndexOf('+'), "original operator diagnostic anchor");
            return Task.CompletedTask;
        });
        await check("Expression extent remains UTF-16 based with Unicode prefix", () =>
        {
            const string script = "log \"😀\"\nlocal x = (2 + 3)\n";
            var parsed = Parse(script);
            Assert(parsed.Success, "parse");
            var expr = ((VariableStatement)parsed.Document.Script.Statements[1]).Value;
            Assert(expr.Extent.Offset == script.IndexOf("(2 + 3)", StringComparison.Ordinal)
                && expr.Extent.Length == 7 && expr.Extent.Line == 2, "UTF-16 offset/line");
            return Task.CompletedTask;
        });
    }

    private static async Task CheckLexerAndRecoveryAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Lexer returns stable token stream on repeated reads", () =>
        {
            var lexer = new Lexer("log \"hello\"\n");
            var first = lexer.Tokenize();
            var second = lexer.Tokenize();
            Assert(ReferenceEquals(first, second) && first.Count == 4, "idempotent tokenization");
            return Task.CompletedTask;
        });
        await check("Parser repeated success returns identical immutable parsed script", () =>
        {
            var tokens = new Lexer("macro Entry {\nlog 'hello'\n}\nlog 'outside'\n").Tokenize();
            var parser = new ScriptParser(tokens);
            var first = parser.Parse();
            var second = parser.Parse();
            Assert(ReferenceEquals(first, second) && first.Success, "stable result on repeated Parse");
            Assert(first.Document.Declarations.Count == 1 && first.Document.Script.Statements.Count == 1,
                "no second parse erases declarations or script");
            return Task.CompletedTask;
        });
        await check("Parser repeated failure preserves diagnostic snapshot and recovered nodes", () =>
        {
            var lexer = new Lexer("local x = )\nlog 'still parsed'\n");
            var parser = new ScriptParser(lexer.Tokenize());
            var first = parser.Parse();
            var second = parser.Parse();
            Assert(ReferenceEquals(first, second) && !first.Success && first.Diagnostics.Count > 0,
                "failed parse is repeatable");
            Assert(first.Document.Script.Statements.Count == 1
                && first.Document.Script.Statements[0] is ActionStatement,
                "recovery output is not destroyed");
            return Task.CompletedTask;
        });
        await check("Invalid string escape is one lexical error without ghost identifiers", () =>
        {
            var lexer = new Lexer("log \"bad\\qtail\"\nlog \"safe\"\n");
            var tokens = lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-STRING", "one error");
            Assert(tokens.Count(t => t.Kind == TokenKind.Name && t.Text == "log") == 2,
                "subsequent valid line retained");
            Assert(!tokens.Any(t => t.Text.Contains("qtail", StringComparison.Ordinal)), "invalid tail swallowed");
            return Task.CompletedTask;
        });
        await check("Invalid Unicode escape recovers before next statement", () =>
        {
            var lexer = new Lexer("log \"bad\\u00G1\"\nlog \"safe\"\n");
            var tokens = lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-STRING", "one unicode error");
            Assert(tokens.Count(t => t.Kind == TokenKind.Name && t.Text == "log") == 2, "next line");
            return Task.CompletedTask;
        });
        await check("Malformed declaration skips its entire inline nested body", () =>
        {
            var parsed = Parse("proc Bad(a = ) { if true { log \"phantom\" } }\nlog \"safe\"\n");
            Assert(parsed.Diagnostics.Count >= 1, "syntax error");
            Assert(parsed.Document.Declarations.Count == 0, "bad declaration not installed");
            Assert(parsed.Document.Script.Statements.Count == 1
                && parsed.Document.Script.Statements[0] is ActionStatement, "no leaked statements");
            return Task.CompletedTask;
        });
        await check("Nested malformed expression with braces preserves parent block", () =>
        {
            var parsed = Parse("if true {\nlocal x = 1, { log \"phantom\" }\n}\nlog \"safe\"\n");
            Assert(parsed.Diagnostics.Count >= 1, "syntax error");
            Assert(parsed.Document.Script.Statements.Count == 2
                && parsed.Document.Script.Statements[0] is IfStatement
                && parsed.Document.Script.Statements[1] is ActionStatement, "outer statements preserved");
            var conditional = (IfStatement)parsed.Document.Script.Statements[0];
            Assert(conditional.ThenBlock.Statements.Count == 0, "phantom statement skipped");
            return Task.CompletedTask;
        });
    }

    private static async Task CheckNoValueSemanticsAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Definitely valueless procedure rejected before host side effects", () =>
        {
            var compiled = Compile("proc Empty() {\nlog \"inside\"\n}\nlog \"before\"\nlocal x = Empty()\n");
            Assert(!compiled.Success && compiled.Program == null, "compile gate");
            Assert(compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"), "stable no-value diagnostic");
            return Task.CompletedTask;
        });
        await check("Valueless nested branch procedure rejected in expression", () =>
        {
            var compiled = Compile("proc Empty(flag) {\nif flag {\nreturn\n} else {\nreturn\n}\n}\nlog text(Empty(true))\n");
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
                "nested no-value return");
            return Task.CompletedTask;
        });
        await check("Procedure with conditional value-return remains conservatively legal", () =>
        {
            var compiled = Compile("proc Maybe(flag) {\nif flag {\nreturn 1\n}\n}\nlocal x = Maybe(true)\n");
            Assert(compiled.Success, "value-returning path preserved");
            return Task.CompletedTask;
        });
        await check("No-value call in argument rejected statically", () =>
        {
            var compiled = Compile("proc Empty() {\nreturn\n}\nlog text(Empty())\n");
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
                "nested expression rejected");
            return Task.CompletedTask;
        });
        await check("Unreachable value return after unit return is rejected before execution", () =>
        {
            var compiled = Compile("proc Empty() {\nreturn\nreturn 42\n}\nlog text(Empty())\n");
            Assert(!compiled.Success && compiled.Program == null, "unreachable value cannot satisfy expression");
            Assert(compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"), "no-value diagnostic");
            return Task.CompletedTask;
        });
        await check("Both branches returning unit make later value return unreachable", () =>
        {
            const string script = "proc Empty(flag) {\nif flag {\nreturn\n} else {\nreturn\n}\nreturn 5\n}\nlog text(Empty(true))\n";
            var compiled = Compile(script);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
                "unreachable return is never counted");
            return Task.CompletedTask;
        });
        await check("Else-if unit exit chain makes trailing value return unreachable", () =>
        {
            const string script = "proc Empty(a,b) {\nif a {\nreturn\n} else if b {\nreturn\n} else {\nreturn\n}\nreturn 5\n}\nlocal x = Empty(true,true)\n";
            var compiled = Compile(script);
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
                "nested else-if exits both paths");
            return Task.CompletedTask;
        });
        await check("Fallthrough branch retains a reachable value return", () =>
        {
            const string script = "proc Maybe(flag) {\nif flag {\nreturn\n}\nreturn 5\n}\nlocal x = Maybe(false)\n";
            var compiled = Compile(script);
            Assert(compiled.Success, "some path reaches value return");
            return Task.CompletedTask;
        });
        await check("Loop body value return stays conservative for possible iterations", () =>
        {
            const string script = "proc Maybe() {\nrepeat 1 {\nreturn 3\n}\n}\nlocal x = Maybe()\n";
            var compiled = Compile(script);
            Assert(compiled.Success, "reachable loop value return");
            return Task.CompletedTask;
        });
        await check("Run statement may invoke procedure returning unit", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("proc Empty() {\nlog \"inside\"\n}\nrun Empty()\n", registry);
            Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:inside" }),
                "run side effect");
        });
        await check("Conditional no-value return faults at runtime with source span", async () =>
        {
            const string script = "proc Maybe(flag) {\nif flag {\nreturn 1\n}\n}\nlocal x = Maybe(false)\n";
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(script, registry, "novalue.mm2");
            Assert(compiled.Success, "conservative compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-NOVALUE",
                "runtime no-value fault");
            Assert(result.Span?.File == "novalue.mm2" && result.Span.Line == 6,
                "precise runtime span");
            Assert(host.Trace.Count == 0, "no unintended host effects");
        });
    }

    private static ParseResult Parse(string script)
        => new ScriptParser(new Lexer(script).Tokenize()).Parse();

    private static CompilationResult Compile(string script)
        => new MacroCompiler().Compile(script, new CommandRegistry());

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
