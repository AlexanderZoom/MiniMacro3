using System;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>
/// Executable LEX-03..LEX-08 conformance and hostile-source regression cases.
/// Deliberately tests compiled scripts as well as direct token metadata.
/// </summary>
internal static class LexicalConformanceBoundaryTests
{
    private static void Require(bool okay, string reason)
    {
        if (!okay) throw new InvalidOperationException(reason);
    }

    private static async Task<RecordingHost> RunSuccess(string script)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(script, registry);
        Require(compiled.Success, "valid conformance fixture compiles: " +
            string.Join(" | ", compiled.Diagnostics.Select(x => x.Code)));
        var host = new RecordingHost();
        var outcome = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(outcome.Status == MacroRunStatus.Completed, "valid conformance fixture executes");
        return host;
    }

    private static void Reject(string script, string code)
    {
        var compiled = new MacroCompiler().Compile(script, new CommandRegistry());
        Require(!compiled.Success && compiled.Diagnostics.Any(x => x.Code == code),
            "lexical rejection: " + code);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("LEX-03 durations retain exact units and milliseconds", () =>
        {
            var lexer = new Lexer("0ms 1.5s 1min", "duration.mm2");
            var values = lexer.Tokenize().Where(t => t.Kind == TokenKind.Duration).ToArray();
            Require(lexer.Diagnostics.Count == 0 && values.Length == 3,
                "three duration tokens");
            Require((TimeSpan)values[0].Literal! == TimeSpan.Zero &&
                (TimeSpan)values[1].Literal! == TimeSpan.FromMilliseconds(1500) &&
                (TimeSpan)values[2].Literal! == TimeSpan.FromMinutes(1),
                "duration suffixes and fractional seconds are exact");
            return Task.CompletedTask;
        });

        await check("LEX-03 unknown suffix, overflow, and huge suffix have bounded errors", () =>
        {
            Reject("wait 2hours\n", "MM2-E-DURATION");
            Reject("wait 999999999999999999999999999999999999min\n", "MM2-E-DURATION");
            var lexer = new Lexer("wait 1" + new string('z', 100_000) + "\n");
            lexer.Tokenize();
            Require(lexer.Diagnostics.Count == 1 && lexer.Diagnostics[0].Code == "MM2-E-DURATION" &&
                lexer.Diagnostics[0].Message.Length < 128, "huge suffix must not enter diagnostic");
            return Task.CompletedTask;
        });

        await check("LEX-04 hash and slash comments preserve quoted text", async () =>
        {
            var host = await RunSuccess("log '#literal // remains' # ignored\n" +
                "log \"one # two // three\" // comment\n");
            Require(host.Trace.SequenceEqual(new[] { "LOG:#literal // remains", "LOG:one # two // three" }),
                "comment delimiters inside quotes are data");
        });

        await check("LEX-05 ASCII identifiers are case-sensitive and underscore-friendly", async () =>
        {
            var host = await RunSuccess("local a_b2 = 7\nlocal A_b2 = 9\nlog text(a_b2)\nlog text(A_b2)\n");
            Require(host.Trace.SequenceEqual(new[] { "LOG:7", "LOG:9" }),
                "distinct ASCII identifiers and underscores");
            Require(!new MacroCompiler().Compile("local 2_bad = 1\n", new CommandRegistry()).Success,
                "identifier may not begin with a number");
            Reject("local ж = 1\n", "MM2-E-LEX");
        });

        await check("LEX-06 invalid character produces bounded, non-injectable source diagnostics", () =>
        {
            var lexer = new Lexer("log 'safe'\r\n\0\r\n", "untrusted.mm2");
            lexer.Tokenize();
            var diagnostic = lexer.Diagnostics.Single(d => d.Code == "MM2-E-LEX");
            Require(diagnostic.Message.Contains("U+0000") && !diagnostic.Message.Contains('\0') &&
                diagnostic.Span.Line == 2 && diagnostic.Span.Column == 1 &&
                diagnostic.Span.File == "untrusted.mm2", "NUL encoded with correct source span");
            Reject("log true!\n", "MM2-E-LEX");
            return Task.CompletedTask;
        });

        await check("LEX-06 any lexical error blocks all earlier host side effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log 'before'\nlog 1illegal\n", registry);
            Require(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-DURATION") &&
                compiled.Program == null, "lexical failure cannot produce executable program");
            await Task.CompletedTask;
        });

        await check("LEX-07 token spans preserve UTF-16 offsets across CRLF and CR", () =>
        {
            var source = "log 'a'\r\nlog 'b'\rlog 'c'\n";
            var lexer = new Lexer(source, "spans.mm2");
            var tokens = lexer.Tokenize().Where(t => t.Kind == TokenKind.Name && t.Text == "log").ToArray();
            Require(lexer.Diagnostics.Count == 0 && tokens.Length == 3, "three log source locations");
            foreach (var token in tokens)
                Require(token.Span.File == "spans.mm2" &&
                    source.Substring(token.Span.Offset, token.Span.Length) == token.Text,
                    "span covers exact source bytes in UTF-16 positions");
            Require(tokens[0].Span.Line == 1 && tokens[0].Span.Column == 1 &&
                tokens[1].Span.Line == 2 && tokens[1].Span.Column == 1 &&
                tokens[2].Span.Line == 3 && tokens[2].Span.Column == 1,
                "mixed-newline line/column mapping");
            return Task.CompletedTask;
        });

        await check("LEX-08 indentation and multiline parenthesized expression execute", async () =>
        {
            var host = await RunSuccess("  log text(\r\n    1 +\r\n    2\r\n  )\n");
            Require(host.Trace.SequenceEqual(new[] { "LOG:3" }),
                "newlines in parentheses do not terminate expression");
        });

        await check("LEX-08 semicolons cannot become hidden statement separators", () =>
        {
            Reject("log 'a'; log 'b'\n", "MM2-E-LEX");
            return Task.CompletedTask;
        });
    }
}
