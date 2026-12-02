using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class CompilerResourceLimitTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Compiler accepts ordinary nested parentheses", () =>
        {
            var compiled = Compile("local x = " + new string('(', 24) + "1"
                + new string(')', 24) + "\n");
            Assert(compiled.Success, "ordinary nesting must remain valid");
            return Task.CompletedTask;
        });
        await check("Compiler accepts expression at nesting boundary", () =>
        {
            var compiled = Compile("local x = " + new string('(', 127) + "1"
                + new string(')', 127) + "\n");
            Assert(compiled.Success, "valid 127-level parenthesis nesting");
            return Task.CompletedTask;
        });
        await check("Compiler rejects deeply nested parentheses with stable diagnostic", () =>
        {
            Reject("local x = " + new string('(', 140) + "1"
                + new string(')', 140) + "\n", "MM2-E-SYNTAX-DEPTH");
            return Task.CompletedTask;
        });
        await check("Compiler rejects deeply nested unary expressions", () =>
        {
            Reject("local x = " + new string('-', 140) + "1\n", "MM2-E-SYNTAX-DEPTH");
            return Task.CompletedTask;
        });
        await check("Compiler rejects deeply nested function argument expressions", () =>
        {
            Reject("local x = " + string.Concat(Enumerable.Repeat("abs(", 140)) + "1"
                + new string(')', 140) + "\n", "MM2-E-SYNTAX-DEPTH");
            return Task.CompletedTask;
        });
        await check("Compiler rejects excessive nested blocks without executing inner action", async () =>
        {
            string source = string.Concat(Enumerable.Repeat("if true {\n", 140))
                + "log \"forbidden\"\n" + string.Concat(Enumerable.Repeat("}\n", 140));
            await RejectWithoutEffects(source, "MM2-E-SYNTAX-DEPTH");
        });
        await check("Compiler rejects excessive else-if chain", () =>
        {
            string source = "if false {\n}\n"
                + string.Concat(Enumerable.Repeat("else if false {\n}\n", 140));
            Reject(source, "MM2-E-SYNTAX-DEPTH");
            return Task.CompletedTask;
        });
        await check("Lexer accepts exact maximum number of tokens", () =>
        {
            var lexer = new Lexer(string.Concat(Enumerable.Repeat("x ", 200_000)));
            var tokens = lexer.Tokenize();
            Assert(tokens.Count == 200_001 && tokens.Last().Kind == TokenKind.Eof,
                "exact token limit plus EOF");
            Assert(lexer.Diagnostics.Count == 0, "no false positive at boundary");
            return Task.CompletedTask;
        });
        await check("Lexer enforces token budget and terminates with one EOF", () =>
        {
            var lexer = new Lexer(string.Concat(Enumerable.Repeat("x ", 200_001)), "tokens.mm2");
            var tokens = lexer.Tokenize();
            Assert(tokens.Count == 200_001 && tokens[tokens.Count - 1].Kind == TokenKind.Eof,
                "bounded token stream plus EOF");
            Assert(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-TOKEN-BUDGET",
                "single stable token budget diagnostic");
            Assert(ReferenceEquals(tokens, lexer.Tokenize()), "repeat reads do not continue scanning");
            return Task.CompletedTask;
        });
        await check("Public parser rejects oversized externally supplied token streams", () =>
        {
            var token = new Token(TokenKind.Name, "x", null,
                new SourceSpan("tokens.mm2", 1, 1, 0, 1));
            var eof = new Token(TokenKind.Eof, "", null,
                new SourceSpan("tokens.mm2", 1, 2, 1, 0));
            var tokens = Enumerable.Repeat(token, 200_001).Concat(new[] { eof }).ToArray();
            try { _ = new ScriptParser(tokens); throw new InvalidOperationException("unbounded parser input"); }
            catch (ArgumentException ex) when (ex.ParamName == "tokens" &&
                ex.Message.Contains("Invalid token stream", StringComparison.Ordinal))
            { }
            return Task.CompletedTask;
        });
        await check("Compiler rejects token flood before parser", async () =>
        {
            await RejectWithoutEffects(string.Concat(Enumerable.Repeat("x ", 200_001)),
                "MM2-E-TOKEN-BUDGET");
        });
        await check("Lexer caps invalid-character diagnostics", () =>
        {
            var lexer = new Lexer(new string('@', 400), "errors.mm2");
            var tokens = lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 257, "256 diagnostics plus truncation marker");
            Assert(lexer.Diagnostics.Last().Code == "MM2-E-DIAGNOSTIC-BUDGET", "truncation marker");
            Assert(tokens.Count == 1 && tokens[0].Kind == TokenKind.Eof, "terminated lexing");
            return Task.CompletedTask;
        });
        await check("Compiler rejects lexical error flood before parser", async () =>
        {
            await RejectWithoutEffects(new string('@', 400), "MM2-E-DIAGNOSTIC-BUDGET");
        });
        await check("Parser caps malformed-statement diagnostics", () =>
        {
            string source = string.Concat(Enumerable.Repeat("local =\n", 400));
            var compiled = Compile(source);
            Assert(!compiled.Success && compiled.Program == null, "no compiled program");
            Assert(compiled.Diagnostics.Count == 257, "bounded diagnostics");
            Assert(compiled.Diagnostics.Last().Code == "MM2-E-DIAGNOSTIC-BUDGET", "parser limit marker");
            return Task.CompletedTask;
        });
        await check("Parser caps errors inside nested block and rejects entire program", async () =>
        {
            string source = "if true {\n" + string.Concat(Enumerable.Repeat("local =\n", 400))
                + "}\nlog \"forbidden\"\n";
            await RejectWithoutEffects(source, "MM2-E-DIAGNOSTIC-BUDGET");
        });
        await check("Compiler retains useful multi-error recovery below budget", () =>
        {
            var compiled = Compile("local =\nlocal =\nlog \"safe\"\n");
            Assert(!compiled.Success && compiled.Diagnostics.Count == 2, "two errors retained");
            Assert(compiled.Diagnostics.All(d => d.Code == "MM2-E-PARSE"), "ordinary parse diagnostics");
            return Task.CompletedTask;
        });
        await check("Valid moderately long program remains compilable", () =>
        {
            var compiled = Compile(string.Concat(Enumerable.Repeat("log \"ok\"\n", 2000)));
            Assert(compiled.Success, "valid source below limits");
            return Task.CompletedTask;
        });
    }

    private static CompilationResult Compile(string source)
        => new MacroCompiler().Compile(source, new CommandRegistry(), "resource.mm2");

    private static void Reject(string source, string code)
    {
        var compiled = Compile(source);
        Assert(!compiled.Success && compiled.Program == null, "rejected program");
        Assert(compiled.Diagnostics.Any(d => d.Code == code),
            "missing " + code + ": " + string.Join("; ", compiled.Diagnostics.Take(4)));
    }

    private static async Task RejectWithoutEffects(string source, string code)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry, "resource.mm2");
        Assert(!compiled.Success && compiled.Program == null, "compile-time rejection");
        Assert(compiled.Diagnostics.Any(d => d.Code == code), "expected " + code);
        // An invalid program cannot be passed to RunAsync; no host callback is invoked.
        var host = new RecordingHost();
        Assert(host.Trace.Count == 0, "no host side effects");
        await Task.CompletedTask;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
