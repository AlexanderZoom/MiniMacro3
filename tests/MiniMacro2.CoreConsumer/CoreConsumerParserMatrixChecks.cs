using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

/// <summary>Independent consumer verification of public PAR-01..PAR-12 APIs.</summary>
internal static class CoreConsumerParserMatrixChecks
{
    internal static async Task RunAsync()
    {
        var source = "log 'script'\n" +
            "macro Sequence(start, step = 2) {\n" +
            "  local value = start\n" +
            "  repeat 2 { value = value + step }\n" +
            "  if value == 5 { log 'match' } else { log 'incorrect' }\n" +
            "}\n";
        var tokens = new Lexer(source, "consumer-parser.mm2").Tokenize();
        var parsed = new ScriptParser(tokens).Parse();
        Require(parsed.Success && parsed.Document.Declarations.Count == 1 &&
            parsed.Document.Declarations[0].Parameters.Count == 2 &&
            parsed.Document.Declarations[0].Parameters[1].DefaultValue != null &&
            parsed.Document.Script.Statements.Count == 1,
            "public AST preserves declaration parameters, defaults and implicit script");

        var commands = new CommandRegistry();
        var program = new MacroCompiler().Compile(source, commands);
        Require(program.Success && program.Program != null, "standalone compiler accepts grammar");
        var host = new ParserConsumerHost();
        var entry = await new MacroRuntime().RunAsync(program.Program!, commands, host, "Sequence",
            entryArguments: new[] { MacroValue.From(1d) });
        Require(entry.Status == MacroRunStatus.Completed && host.Logs.SequenceEqual(new[] { "match" }),
            "public named-entry execution respects default argument and scopes");
        host.Logs.Clear();
        var implicitRun = await new MacroRuntime().RunAsync(program.Program!, commands, host);
        Require(implicitRun.Status == MacroRunStatus.Completed && host.Logs.SequenceEqual(new[] { "script" }),
            "implicit script remains isolated from named entry");

        const string invalid = "log 'NEVER_RUN'\nlocal a = )\n" +
            "log 'NEVER_RUN'\nlocal b = )\n";
        var parseFailed = new ScriptParser(new Lexer(invalid).Tokenize()).Parse();
        Require(!parseFailed.Success && parseFailed.Diagnostics.Count >= 2 &&
            parseFailed.Document.Script.Statements.Count == 2,
            "parser recovers multiple errors and retains only valid AST statements");
        var compilation = new MacroCompiler().Compile(invalid, commands);
        Require(!compilation.Success && compilation.Program == null && host.Logs.Count == 1,
            "invalid compilation cannot start partial execution");
        Console.WriteLine("CoreConsumer parser conformance and multi-error safety PASS");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private sealed class ParserConsumerHost : IExecutionHost
    {
        internal List<string> Logs { get; } = new();
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
            => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Logs.Add(message);
            return Task.CompletedTask;
        }
    }
}
