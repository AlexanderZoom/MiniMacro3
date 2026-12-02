using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>Public syntax and diagnostics contracts consumed without Automation or host plugins.</summary>
internal static class CoreConsumerSyntaxChecks
{
    internal static void Run()
    {
        const string source = "\uFEFFmacro Entry {\r\nlog('ok')\r\n}\nlog 'script'\n";
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry, "consumer.mm2");
        Require(compiled.Success, "Core-only syntax compilation");
        var lexer = new Lexer(source, "consumer.mm2");
        var tokens = lexer.Tokenize();
        Require(lexer.Diagnostics.Count == 0 && tokens[0].Span.Offset == 1, "BOM offset");
        var parsed = new ScriptParser(tokens).Parse();
        Require(parsed.Success && parsed.Document.Declarations.Count == 1, "public parser");
        var declaration = parsed.Document.Declarations[0];
        Require(declaration.Extent.Offset == 1 && declaration.Extent.Length == source.IndexOf('}') + 1 - 1,
            "public declaration extent");
        var action = (ActionStatement)declaration.Body.Statements.Single();
        Require(action.Extent.Length == "log('ok')".Length, "public statement extent");
        Require(parsed.Document.Script.Extent.Offset == source.LastIndexOf("log", StringComparison.Ordinal),
            "public implicit script extent");
        var unclosed = new MacroCompiler().Compile("log 'before'\r\nlog (1 +\n",
            registry, "unclosed.mm2");
        Require(!unclosed.Success && unclosed.Program == null, "invalid program blocked");
        var diagnostic = unclosed.Diagnostics.Single(d => d.Code == "MM2-E-LEX-PAREN");
        Require(diagnostic.Span.File == "unclosed.mm2" && diagnostic.Span.Line == 2
            && diagnostic.Span.Column == 5 && diagnostic.Span.Length == 1,
            "public error position points to opening parenthesis");
        // Core-only public compiler enforces per-token memory bounds even when
        // the aggregate token budget is nowhere near exhaustion.
        var oversizedName = new MacroCompiler().Compile(
            "local " + new string('n', 4097) + " = 1\nlog 'unsafe'\n", registry);
        Require(!oversizedName.Success && oversizedName.Program == null &&
            oversizedName.Diagnostics.Count == 1 &&
            oversizedName.Diagnostics[0].Code == "MM2-E-IDENTIFIER-BUDGET",
            "Core consumer rejects oversized identifier");
        var oversizedDuration = new MacroCompiler().Compile(
            "wait " + new string('9', 4097) + "min\nlog 'unsafe'\n", registry);
        Require(!oversizedDuration.Success && oversizedDuration.Program == null &&
            oversizedDuration.Diagnostics.Count == 1 &&
            oversizedDuration.Diagnostics[0].Code == "MM2-E-LITERAL-BUDGET",
            "Core consumer rejects oversized numeric coefficient before conversion");
        var oversizedLexicalSource = new Lexer("#" + new string('a', 4 * 1024 * 1024));
        Require(oversizedLexicalSource.Tokenize().Count == 1 &&
            oversizedLexicalSource.Diagnostics.Single().Code == "MM2-E-SOURCE-BUDGET",
            "independent Core consumer observes the Lexer size gate");
        var boundedString = new Lexer("'" + new string('x', 1_048_577) + "'\n");
        boundedString.Tokenize();
        Require(boundedString.Diagnostics.Count == 1 &&
            boundedString.Diagnostics[0].Code == "MM2-E-LITERAL-BUDGET",
            "Core consumer rejects unbounded decoded string");
        var duration = new Lexer("0.000499999999999999999999999s 0.0005s").Tokenize()
            .Where(t => t.Kind == TokenKind.Duration).ToArray();
        Require(duration.Length == 2 && (TimeSpan)duration[0].Literal! == TimeSpan.Zero
            && (TimeSpan)duration[1].Literal! == TimeSpan.FromMilliseconds(1),
            "public duration rounding is exact at half-ms");
        var maxDuration = new Lexer("922337203685477.499999999999ms").Tokenize()
            .Single(t => t.Kind == TokenKind.Duration);
        Require((TimeSpan)maxDuration.Literal! == TimeSpan.FromTicks(9223372036854770000L),
            "public TimeSpan whole-millisecond boundary");
        var beyondMax = new MacroCompiler().Compile("wait 922337203685477.5ms\n", registry);
        Require(!beyondMax.Success && beyondMax.Program == null
            && beyondMax.Diagnostics.Any(d => d.Code == "MM2-E-DURATION"),
            "Core consumer rejects half-ms overflow");
        var unreachableReturn = new MacroCompiler().Compile(
            "if Value() { log 'bad' }\nproc Value() {\nrepeat 1 {\nbreak\nreturn true\n}\nreturn 7\n}\n",
            registry);
        Require(!unreachableReturn.Success && unreachableReturn.Program == null
            && unreachableReturn.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
            "Core consumer ignores return type after loop break");
        var knownBranch = new MacroCompiler().Compile(
            "local x = true\nif true { x = 3 }\nif x { log \"bad\" }\n", registry);
        Require(!knownBranch.Success && knownBranch.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
            "Core-only public binder propagates deterministic branch assignment");
        var nestedConstant = new MacroCompiler().Compile(
            "local x = true\nif (2 + 3) == 5 { x = 3 }\nif x { log \"bad\" }\n", registry);
        Require(!nestedConstant.Success && nestedConstant.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
            "public compiler infers nested arithmetic boolean flow");
        var compoundDeadReturn = new MacroCompiler().Compile(
            "local x = Value()\nproc Value() { if false and true { return 1 } }\n", registry);
        Require(!compoundDeadReturn.Success && compoundDeadReturn.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
            "public compiler excludes algebraically dead return");
        var certainLoopReturn = new MacroCompiler().Compile(
            "if Value() { log 'bad' }\nproc Value() { repeat 1 { return 2 }\nreturn true }\n", registry);
        Require(!certainLoopReturn.Success && certainLoopReturn.Diagnostics.Any(d => d.Code == "MM2-E-CONDITION-TYPE"),
            "public consumer ignores return after compulsory loop return");
        var uncertainLoopReturn = new MacroCompiler().Compile(
            "if Value(0) { log 'ok' }\nproc Value(n) { repeat n { return 2 }\nreturn true }\n", registry);
        Require(uncertainLoopReturn.Success, "public consumer preserves dynamically reachable return");
        var deadReturn = new MacroCompiler().Compile(
            "local x = Value()\nproc Value() { while false { return 1 } }\n", registry);
        Require(!deadReturn.Success && deadReturn.Diagnostics.Any(d => d.Code == "MM2-E-NOVALUE"),
            "Core-only public compiler excludes unreachable return");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
