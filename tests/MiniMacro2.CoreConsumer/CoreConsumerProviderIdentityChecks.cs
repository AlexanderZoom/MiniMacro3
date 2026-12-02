using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public API contract exercised without an Automation assembly reference.</summary>
internal static class CoreConsumerProviderIdentityChecks
{
    private static CommandDescriptor Export(string provider, string version, string name)
        => new CommandDescriptor(provider, version, name, name, CommandKind.Action,
            0, 0, "", (_, token) => Task.FromResult(MacroValue.Unit));

    private static void Reject(Action request)
    {
        try { request(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Core-only lifecycle accepted an invalid provider identity");
    }

    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        registry.Register(Export("consumer.plugin", "1", "ping"));
        var before = registry.Snapshot();
        var program = new MacroCompiler().Compile("ping\n", registry);
        if (!program.Success || program.Program == null)
            throw new InvalidOperationException("Core-only plugin fixture did not compile");
        Reject(() => registry.RemoveProviderIfVersion("consumer.plugin", new string('v', 65)));
        Reject(() => registry.RemoveProviders(new[] { "consumer.plugin", "\uD800" }));
        Reject(() => registry.TryApplyChanges(before.Revision,
            new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                Array.Empty<CommandDescriptor[]>(), new[] { "consumer.plugin" },
                new[] { new KeyValuePair<string, string>("consumer.plugin", "1\n") })));
        if (registry.Snapshot().Revision != before.Revision)
            throw new InvalidOperationException("Rejected provider metadata changed the catalog revision");
        var trace = new List<string>();
        var run = await new MacroRuntime().RunAsync(program.Program, registry, new MetadataConsumerHost(trace));
        if (run.Status != MacroRunStatus.Completed)
            throw new InvalidOperationException("Rejected provider metadata invalidated compiled code");
        registry.RemoveProviderIfVersion("consumer.plugin", "1");
        if (registry.Snapshot().Commands.Count != 0)
            throw new InvalidOperationException("Valid versioned provider removal failed");
    }

    private sealed class MetadataConsumerHost : IExecutionHost
    {
        private readonly List<string> _trace;
        internal MetadataConsumerHost(List<string> trace) { _trace = trace; }
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            _trace.Add(message);
            return Task.CompletedTask;
        }
    }
}
