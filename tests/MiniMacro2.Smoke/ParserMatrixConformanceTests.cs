using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>
/// Normative PAR-01..PAR-12 acceptance fixtures: positive execution, negative
/// compilation, and recoverable AST. Never starts host work on invalid input.
/// </summary>
internal static class ParserMatrixConformanceTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task Execute(string source, string? entry, params string[] trace)
    {
        var commands = new CommandRegistry();
        var build = new MacroCompiler().Compile(source, commands);
        Require(build.Success && build.Program != null,
            "valid parser fixture rejected: " + string.Join(";", build.Diagnostics));
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(build.Program!, commands, host, entry);
        Require(run.Status == MacroRunStatus.Completed, "execution: " + run.ErrorCode);
        Require(host.Trace.SequenceEqual(trace), "unexpected host trace: " + string.Join(";", host.Trace));
    }

    private static void Reject(string source, string diagnostic)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Require(!compiled.Success && compiled.Program == null, "invalid source compiled");
        Require(compiled.Diagnostics.Any(d => d.Code == diagnostic),
            "missing " + diagnostic + ": " + string.Join(";", compiled.Diagnostics));
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("PAR-01 implicit script and named macros execute independently", async () =>
        {
            const string source = "log 'implicit'\nmacro Named() { log 'named' }\n";
            var lexer = new Lexer(source);
            var parsed = new ScriptParser(lexer.Tokenize()).Parse();
            Require(parsed.Success && parsed.Document.Script.Statements.Count == 1 &&
                parsed.Document.Declarations.Count == 1, "single implicit script and declared macro");
            await Execute(source, null, "LOG:implicit");
            await Execute(source, "Named", "LOG:named");
            await Execute("macro Only { log 'named' }\n", "Only", "LOG:named");
        });

        await check("PAR-02 optional declaration parentheses and forward calls", async () =>
        {
            await Execute("run First\nrun Second()\nproc First { log 'a' }\nmacro Second() { log 'b' }\n",
                null, "LOG:a", "LOG:b");
            Reject("log 'before'\nproc Same {}\nproc Same() {}\n", "MM2-E-NAME-DUP");
            Reject("log 'before'\nmacro Outer {\nproc Inner {}\n}\n", "MM2-E-PARSE");
        });

        await check("PAR-03 required and defaulted parameters preserve ordering", async () =>
        {
            await Execute("proc Add(a, b = 2) { return a + b }\nlog text(Add(3))\nlog text(Add(3, 4))\n",
                null, "LOG:5", "LOG:7");
            Reject("log 'before'\nproc F(a = 2, b) { return b }\n", "MM2-E-PARAM-ORDER");
            Reject("log 'before'\nproc F(a = 1 + 2) { return a }\n", "MM2-E-PARAM-DEFAULT");
            Reject("log 'before'\nproc F(a, a) { return a }\n", "MM2-E-PARAM-DUP");
        });

        await check("PAR-04 run syntax never becomes expression or implicit proc call", async () =>
        {
            await Execute("run First\nrun Second(5)\nproc First { log 'one' }\n" +
                "proc Second(v) { log text(v) }\n", null, "LOG:one", "LOG:5");
            Reject("log 'before'\nrun Missing\n", "MM2-E-UNKNOWN-MACRO");
            Reject("log 'before'\nlocal value = run First()\nproc First { return 1 }\n", "MM2-E-PARSE");
        });

        await check("PAR-05 nested if else-if else and empty branch", async () =>
        {
            await Execute("if true { if false {} else if true { log 'nested' } else {} }\n" +
                "if false { log 'wrong' } else { log 'last' }\n",
                null, "LOG:nested", "LOG:last");
            Reject("log 'before'\nelse { log 'bad' }\n", "MM2-E-PARSE");
            Reject("log 'before'\nif true { log 'incomplete'\n", "MM2-E-PARSE");
        });

        await check("PAR-06 scoped while and repeat require complete blocks", async () =>
        {
            await Execute("local i = 0\nrepeat 2 { i = i + 1 }\n" +
                "while i < 3 { i = i + 1 }\nlog text(i)\n", null, "LOG:3");
            Reject("log 'before'\nwhile true log 'invalid'\n", "MM2-E-PARSE");
            Reject("log 'before'\nrepeat { log 'invalid' }\n", "MM2-E-PARSE");
        });

        await check("PAR-07 inclusive for range and syntax rejection", async () =>
        {
            await Execute("for index in 2..4 { log text(index) }\n", null,
                "LOG:2", "LOG:3", "LOG:4");
            Reject("log 'before'\nfor index 1..3 { log 'invalid' }\n", "MM2-E-PARSE");
            Reject("log 'before'\nfor index in 1.. { log 'invalid' }\n", "MM2-E-PARSE");
        });

        await check("PAR-08 precedence parentheses unary and quoted literal", async () =>
        {
            await Execute("log text((2 + 3) * 4)\nif not false and 1 + 2 * 3 == 7 {" +
                " log 'quoted # // text' }\n", null, "LOG:20", "LOG:quoted # // text");
            Reject("log 'before'\nlocal x = 3 +\n", "MM2-E-PARSE");
            Reject("log 'before'\nif 1 < 2 < 3 {}\n", "MM2-E-COMPARE-CHAIN");
        });

        await check("PAR-09 break and continue operate within nested loop", async () =>
        {
            await Execute("repeat 2 { for i in 1..3 { if i == 2 { continue }" +
                " if i == 3 { break } log text(i) } }\n", null, "LOG:1", "LOG:1");
            Reject("log 'before'\nbreak\n", "MM2-E-LOOP");
            Reject("log 'before'\ncontinue\n", "MM2-E-LOOP");
        });

        await check("PAR-10 value return and implicit top-level early exit", async () =>
        {
            await Execute("log 'start'\nreturn\nlog 'unreachable'\n", null, "LOG:start");
            await Execute("proc Value() { return 6 }\nlog text(Value())\n", null, "LOG:6");
            Reject("log 'before'\nproc Void() { return }\nlog text(Void())\n", "MM2-E-NOVALUE");
        });

        await check("PAR-11 multiple syntax errors recover safely without a program", () =>
        {
            const string source = "log 'before'\nlocal x = )\nlog 'middle'\n" +
                "local y = )\nlog 'after'\n";
            var lexer = new Lexer(source);
            var parsed = new ScriptParser(lexer.Tokenize()).Parse();
            Require(!parsed.Success && parsed.Diagnostics.Count >= 2 &&
                parsed.Diagnostics.All(d => d.Code == "MM2-E-PARSE") &&
                parsed.Document.Script.Statements.Count == 3,
                "two parse diagnostics with three retained valid AST actions");
            var second = new ScriptParser(new Lexer(source).Tokenize());
            var firstResult = second.Parse();
            Require(ReferenceEquals(firstResult, second.Parse()), "idempotent parse snapshot");
            var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
            Require(!compiled.Success && compiled.Program == null, "no executable partial program");
            return Task.CompletedTask;
        });

        await check("PAR-12 inline brace else and empty block boundaries", async () =>
        {
            await Execute("if false {} else { log 'else' }\nif true {}\n" +
                "repeat 0 {}\n", null, "LOG:else");
            Reject("log 'before'\nif true { log 'a' } }\n", "MM2-E-PARSE");
            Reject("log 'before'\nif true { log 'a' \n", "MM2-E-PARSE");
        });
    }
}
