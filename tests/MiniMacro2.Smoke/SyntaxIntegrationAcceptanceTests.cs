using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class SyntaxIntegrationAcceptanceTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("PAR implicit script and named entry are isolated", async () =>
        {
            const string source = "log 'script'\nmacro Entry {\nlog 'entry'\n}\n";
            await Trace(source, null, "LOG:script");
            await Trace(source, "Entry", "LOG:entry");
        });
        await check("PAR declarations allow omitted and empty parameter lists", async () =>
        {
            const string source = "macro Start {\nrun First\nrun Second()\n}\n"
                + "proc First {\nlog 'first'\n}\nproc Second() {\nlog 'second'\n}\n";
            await Trace(source, "Start", "LOG:first", "LOG:second");
        });
        await check("PAR declaration duplicate and nested declaration reject before effects", () =>
        {
            Reject("log 'before'\nmacro A {}\nmacro A {}\n", "MM2-E-NAME-DUP");
            Reject("log 'before'\nmacro A {\nproc Nested {}\n}\n", "MM2-E-PARSE");
            return Task.CompletedTask;
        });
        await check("PAR optional default arguments evaluated per call", async () =>
        {
            const string source = "proc Add(a, b = 3) {\nreturn a + b\n}\n"
                + "log text(Add(2))\nlog text(Add(2, 4))\n";
            await Trace(source, null, "LOG:5", "LOG:6");
        });
        await check("PAR nonconstant defaults and required-after-optional reject", () =>
        {
            Reject("log 'before'\nproc Bad(a = 1 + 2) {\nreturn a\n}\n", "MM2-E-PARAM-DEFAULT");
            Reject("log 'before'\nproc Bad(a = 1, b) {\nreturn b\n}\n", "MM2-E-PARAM-ORDER");
            return Task.CompletedTask;
        });
        await check("PAR run is statement only and requires resolved target", () =>
        {
            Reject("log 'before'\nrun Missing()\n", "MM2-E-UNKNOWN-MACRO");
            Reject("log 'before'\nlocal x = run Missing()\n", "MM2-E-PARSE");
            return Task.CompletedTask;
        });
        await check("PAR if else-if else and empty blocks execute correct branch", async () =>
        {
            const string source = "if false {} else if true {\nlog 'yes'\n} else {\nlog 'no'\n}\n"
                + "if true {} else {\nlog 'bad'\n}\n";
            await Trace(source, null, "LOG:yes");
        });
        await check("PAR stray else and unclosed if reject before effects", () =>
        {
            Reject("log 'before'\nelse {\nlog 'bad'\n}\n", "MM2-E-PARSE");
            Reject("log 'before'\nif true {\nlog 'bad'\n", "MM2-E-PARSE");
            return Task.CompletedTask;
        });
        await check("PAR repeat while break continue terminate without leaking effects", async () =>
        {
            const string source = "local n = 0\nrepeat 3 {\nn = n + 1\nif n == 2 {\ncontinue\n}\nlog text(n)\n}\n"
                + "while true {\nlog 'end'\nbreak\nlog 'bad'\n}\n";
            await Trace(source, null, "LOG:1", "LOG:3", "LOG:end");
        });
        await check("PAR for range is inclusive and local index cannot be assigned", async () =>
        {
            await Trace("for i in 1..3 {\nlog text(i)\n}\n", null, "LOG:1", "LOG:2", "LOG:3");
            Reject("log 'before'\nfor i in 1..2 {\ni = 9\n}\n", "MM2-E-LOOP-READONLY");
        });
        await check("PAR break and continue outside loops reject before effects", () =>
        {
            Reject("log 'before'\nbreak\n", "MM2-E-LOOP");
            Reject("log 'before'\ncontinue\n", "MM2-E-LOOP");
            return Task.CompletedTask;
        });
        await check("PAR return value and no-value expression contract", async () =>
        {
            await Trace("proc Value() {\nreturn 7\n}\nlog text(Value())\n", null, "LOG:7");
            Reject("log 'before'\nproc Empty() {\nreturn\n}\nlog text(Empty())\n", "MM2-E-NOVALUE");
        });
        await check("PAR precedence, short circuit and comparison chain", async () =>
        {
            await Trace("log text(2 + 3 * 4)\nif true or false and false {\nlog 'true'\n}\n",
                null, "LOG:14", "LOG:true");
            Reject("log 'before'\nif 1 < 2 < 3 {\nlog 'bad'\n}\n", "MM2-E-COMPARE-CHAIN");
        });
        await check("PAR malformed statement recovery retains subsequent AST without executing", () =>
        {
            const string source = "log 'before'\nlocal x = )\nlog 'after'\n";
            var lexer = new Lexer(source);
            var parsed = new ScriptParser(lexer.Tokenize()).Parse();
            Assert(!parsed.Success && parsed.Document.Script.Statements.Count == 2, "recovered AST");
            var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
            Assert(!compiled.Success && compiled.Program == null, "execution cannot begin");
            return Task.CompletedTask;
        });
        await check("PAR empty blocks and CR-only newlines are accepted", async () =>
        {
            await Trace("if true {}\rrepeat 0 {}\rlog 'done'\r", null, "LOG:done");
        });
    }

    private static async Task Trace(string source, string? entry, params string[] expected)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join("; ", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, entry);
        Assert(result.Status == MacroRunStatus.Completed, "runtime: " + result.ErrorCode);
        Assert(host.Trace.SequenceEqual(expected), "trace: " + string.Join(",", host.Trace));
    }

    private static void Reject(string source, string code)
    {
        var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
        Assert(!compiled.Success && compiled.Program == null, "rejected before execution");
        Assert(compiled.Diagnostics.Any(d => d.Code == code),
            "expected " + code + "; actual: " + string.Join("; ", compiled.Diagnostics));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
