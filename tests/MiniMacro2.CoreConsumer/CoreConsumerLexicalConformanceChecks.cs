using System;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>Public Core-only lexical contracts, independent of Automation.</summary>
internal static class CoreConsumerLexicalConformanceChecks
{
    internal static async Task RunAsync()
    {
        var tokens = new Lexer("1.5s 0ms", "consumer-lex.mm2").Tokenize();
        Require(tokens[0].Kind == TokenKind.Duration &&
            (TimeSpan)tokens[0].Literal! == TimeSpan.FromMilliseconds(1500) &&
            tokens[1].Kind == TokenKind.Duration &&
            (TimeSpan)tokens[1].Literal! == TimeSpan.Zero,
            "public duration literals preserve fractional precision");

        var large = new MacroCompiler().Compile("wait 1" + new string('q', 50000), new CommandRegistry());
        Require(!large.Success && large.Diagnostics.Any(d => d.Code == "MM2-E-DURATION") &&
            large.Diagnostics.Max(d => d.Message.Length) < 128,
            "hostile suffix cannot flood public compiler diagnostics");

        var unknown = new Lexer("log true\r\n\0\r\n", "consumer-lex.mm2");
        unknown.Tokenize();
        var invalid = unknown.Diagnostics.Single(d => d.Code == "MM2-E-LEX");
        Require(invalid.Message.Contains("U+0000") && !invalid.Message.Contains('\0') &&
            invalid.Span.Line == 2 && invalid.Span.Column == 1,
            "control character diagnostic is printable and located");

        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(
            "local alpha_1 = 2\nlog text(\r\n  alpha_1 + 3\r\n)\n", registry);
        Require(compiled.Success, "Core-only multiline lexical script compiles");
        var host = new LexicalConsumerHost();
        var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(run.Status == MacroRunStatus.Completed && host.Messages.SequenceEqual(new[] { "5" }),
            "Core-only multiline script invokes host exactly once");
        Console.WriteLine("CoreConsumer lexical conformance and diagnostic boundary PASS");
    }

    private static void Require(bool okay, string explanation)
    {
        if (!okay) throw new InvalidOperationException(explanation);
    }

    private sealed class LexicalConsumerHost : IExecutionHost
    {
        internal System.Collections.Generic.List<string> Messages { get; } = new();
        public System.Collections.Generic.IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan time, System.Threading.CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, System.Threading.CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
