using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public catalog cache and revision behavior from an Automation-free consumer.</summary>
internal static class CoreConsumerCatalogCacheChecks
{
    internal static async Task RunAsync()
    {
        int effects = 0;
        CommandDescriptor Make(string version) => new CommandDescriptor(
            "third.party", version, "emit", "consumer_emit", CommandKind.Action, 0, 0, "",
            (_, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                effects++;
                return Task.FromResult(MacroValue.Unit);
            });

        var registry = new CommandRegistry();
        var first = registry.Snapshot();
        if (!ReferenceEquals(first, registry.Snapshot()))
            throw new InvalidOperationException("Empty catalog snapshot not reused");

        registry.Register(Make("1"));
        var bound = registry.Snapshot();
        var compiled = new MacroCompiler().Compile("consumer_emit\n", registry);
        if (!compiled.Success || compiled.Program == null)
            throw new InvalidOperationException("Core-only cache test compile failed");
        for (int i = 0; i < 4; i++)
        {
            // This consumer intentionally references only Core; the independent
            // host is supplied by the existing CoreConsumer executable.
            var outcome = await new MacroRuntime().RunAsync(compiled.Program, registry,
                new ConsumerHost(new List<string>()));
            if (outcome.Status != MacroRunStatus.Completed)
                throw new InvalidOperationException("Core-only cached execution failed");
            if (!ReferenceEquals(bound, registry.Snapshot()))
                throw new InvalidOperationException("Run unexpectedly rebuilt provider inventory");
        }
        if (effects != 4) throw new InvalidOperationException("Callback count incorrect");
        registry.ReplaceProviderIfVersion("third.party", "1", new[] { Make("2") });
        var newer = registry.Snapshot();
        if (ReferenceEquals(bound, newer) || newer.Providers[0].ProviderVersion != "2")
            throw new InvalidOperationException("Upgrade did not replace snapshot");
        if ((await new MacroRuntime().RunAsync(compiled.Program, registry,
                new ConsumerHost(new List<string>()))).Status != MacroRunStatus.CatalogMismatch)
            throw new InvalidOperationException("Old compilation survived provider upgrade");
        registry.RemoveProvider("third.party");
        if (registry.Snapshot().Commands.Count != 0 || bound.Commands.Count != 1)
            throw new InvalidOperationException("Removal changed an old immutable catalog");
    }
}
