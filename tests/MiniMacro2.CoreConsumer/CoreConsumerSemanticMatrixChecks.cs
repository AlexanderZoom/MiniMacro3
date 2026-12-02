using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent assembly checks SEM typing, scope and stale-catalog safeguards.</summary>
internal static class CoreConsumerSemanticMatrixChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        const string program = "local x = 1\nif true { local x = 3\nlog text(x) }\n" +
            "log text(x)\nproc Add(a, b = 2) { return a + b }\nlog text(Add(5))\n";
        var compiled = new MacroCompiler().Compile(program, registry);
        Require(compiled.Success && compiled.Program != null, "public semantic compilation");
        var host = new ConsumerSemanticHost();
        var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(run.Status == MacroRunStatus.Completed &&
            host.Messages.SequenceEqual(new[] { "3", "1", "7" }),
            "lexical shadowing and defaulted value-returning procedure");

        foreach (string source in new[] {
            "if 1 { log 'no' }\n", "local x = 1 + 'invalid'\n",
            "local x = x + 1\n", "local x = 1 == '1'\n",
            "proc Unit() { return }\nlog text(Unit())\n" })
        {
            var negative = new MacroCompiler().Compile("log 'SHOULD_NOT_RUN'\n" + source, registry);
            Require(!negative.Success && negative.Program == null && host.Messages.Count == 3,
                "invalid semantic program cannot run existing log statements: " + source);
        }

        int callbacks = 0;
        registry.Register(new CommandDescriptor("semantic.consumer", "1", "emit", "consumer_emit",
            CommandKind.Action, 0, 0, "", (arguments, token) =>
            {
                callbacks++;
                return Task.FromResult(MacroValue.Unit);
            }));
        var external = new MacroCompiler().Compile("consumer_emit\n", registry);
        Require(external.Success && external.Program != null,
            "independent provider can bind without Automation");
        var first = await new MacroRuntime().RunAsync(external.Program!, registry, host);
        Require(first.Status == MacroRunStatus.Completed && callbacks == 1,
            "stable catalog dispatches one callback");
        registry.ReplaceProvider("semantic.consumer", new[] {
            new CommandDescriptor("semantic.consumer", "2", "emit", "consumer_emit",
                CommandKind.Action, 0, 0, "", (arguments, token) => Task.FromResult(MacroValue.Unit))
        });
        var stale = await new MacroRuntime().RunAsync(external.Program!, registry, host);
        Require(stale.Status == MacroRunStatus.CatalogMismatch && callbacks == 1,
            "stale compiled catalog rejected before new execution");
        Console.WriteLine("CoreConsumer SEM scope, types, defaults and catalog binding PASS");
    }

    private static void Require(bool okay, string message)
    {
        if (!okay) throw new InvalidOperationException(message);
    }

    private sealed class ConsumerSemanticHost : IExecutionHost
    {
        internal List<string> Messages { get; } = new();
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan delay, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}
