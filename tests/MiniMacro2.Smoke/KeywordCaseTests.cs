using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class KeywordCaseTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Uppercase declaration keyword reports explicit case diagnostic", () =>
        {
            Reject("PROC Work() { return 1 }\n", "PROC", 1);
            return Task.CompletedTask;
        });
        await check("Mixed-case conditional keyword reports explicit case diagnostic", () =>
        {
            Reject("If true { log \"wrong\" }\n", "If", 1);
            return Task.CompletedTask;
        });
        await check("Uppercase boolean literal reports explicit case diagnostic", () =>
        {
            Reject("local ready = TRUE\n", "TRUE", 15);
            return Task.CompletedTask;
        });
        await check("Uppercase logical operator reports explicit case diagnostic", () =>
        {
            Reject("local ready = true AND false\n", "AND", 20);
            return Task.CompletedTask;
        });
        await check("Mixed-case waituntil reports explicit case diagnostic", () =>
        {
            Reject("local x = WaitUntil(true, 1ms)\n", "WaitUntil", 11);
            return Task.CompletedTask;
        });
        await check("Identifier containing keyword substring remains valid", () =>
        {
            Accept("local IfReady = true\nlocal NotNow = false\nlog text(IfReady and not NotNow)\n");
            return Task.CompletedTask;
        });
        await check("Host names are not globally lowercased by lexer", () =>
        {
            var lexer = new Lexer("CustomAction 1\n");
            lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 0, "custom command remains case-sensitive");
            return Task.CompletedTask;
        });
        await check("Multiple independent keyword case diagnostics survive lexing", () =>
        {
            var lexer = new Lexer("IF TRUE {\nRETURN FALSE\n}\n");
            lexer.Tokenize();
            Assert(lexer.Diagnostics.Count == 4 && lexer.Diagnostics.All(d => d.Code == "MM2-E-KEYWORD-CASE"),
                "four keyword diagnostics");
            return Task.CompletedTask;
        });
    }

    private static void Reject(string source, string keyword, int column)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry(), "case.mm2");
        Assert(!compiled.Success && compiled.Program == null, "invalid casing accepted");
        var diagnostic = compiled.Diagnostics.FirstOrDefault(d => d.Code == "MM2-E-KEYWORD-CASE");
        Assert(diagnostic != null && diagnostic.Span.File == "case.mm2" && diagnostic.Span.Line == 1
            && diagnostic.Span.Column == column && diagnostic.Span.Length == keyword.Length,
            "exact case diagnostic span");
        Assert(diagnostic!.Message.Contains(keyword.ToLowerInvariant(), StringComparison.Ordinal), "lowercase hint");
    }

    private static void Accept(string source)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(compiled.Success, "valid identifiers: " + string.Join(";", compiled.Diagnostics));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
