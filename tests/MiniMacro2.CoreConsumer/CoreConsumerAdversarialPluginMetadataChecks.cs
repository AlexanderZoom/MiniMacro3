using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public API regression: consumer never needs Automation to reject rogue plugin metadata.</summary>
internal static class CoreConsumerAdversarialPluginMetadataChecks
{
    internal static async Task RunAsync()
    {
        const string secret = "CONSUMER_PLUGIN_PRIVATE_PAYLOAD";
        int callbackCount = 0;
        CommandDescriptor Make() => new CommandDescriptor("ext.metadata", "1", "send", "ext_send",
            CommandKind.Action, 1, 1, "", (args, token) =>
            {
                callbackCount++;
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: new[] { MacroValueKind.String });

        var registry = new CommandRegistry();
        registry.Register(Make());
        var baseline = registry.Snapshot();
        var compiled = new MacroCompiler().Compile("ext_send 'safe'\n", registry);
        Require(compiled.Success && compiled.Program != null, "baseline compile");

        // Malformed external Count/indexer, and hostile IEnumerable MoveNext,
        // must be converted to safe ArgumentException before publication.
        Reject("argumentTypes", secret, () => new CommandDescriptor("ext.metadata", "1", "bad", "bad_types",
            CommandKind.Action, 1, 1, "", (args, token) => Task.FromResult(MacroValue.Unit),
            argumentTypes: new BrokenTypes(secret)));
        Reject("exports", secret, () => registry.ReplaceProvider("ext.metadata",
            new BrokenExports(Make(), secret)));
        Reject("expectedVersions", secret, () => new ProviderCatalogChanges(
            Array.Empty<IEnumerable<CommandDescriptor>>(),
            new[] { (IEnumerable<CommandDescriptor>)new[] { Make() } },
            Array.Empty<string>(), new BrokenGuards(secret)));
        Require(ReferenceEquals(registry.Snapshot(), baseline), "rejected mutations must not change revision");

        var host = new ConsumerHost(new List<string>());
        var run = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(run.Status == MacroRunStatus.Completed && callbackCount == 1,
            "original export executes after hostile provider rejection");
    }

    private static void Reject(string field, string secret, Action operation)
    {
        try { operation(); }
        catch (ArgumentException ex) when (ex.ParamName == field && ex.InnerException == null &&
            !ex.ToString().Contains(secret, StringComparison.Ordinal))
        { return; }
        throw new InvalidOperationException("Public consumer metadata boundary leaked or accepted bad metadata");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private sealed class BrokenTypes : IReadOnlyList<MacroValueKind>
    {
        private readonly string _secret;
        internal BrokenTypes(string secret) { _secret = secret; }
        public int Count => 1;
        public MacroValueKind this[int index] => throw new InvalidOperationException(_secret);
        public IEnumerator<MacroValueKind> GetEnumerator() => throw new InvalidOperationException(_secret);
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BrokenExports : IEnumerable<CommandDescriptor>
    {
        private readonly string _secret;
        private readonly CommandDescriptor _descriptor;
        internal BrokenExports(CommandDescriptor descriptor, string secret)
        {
            _descriptor = descriptor;
            _secret = secret;
        }
        public IEnumerator<CommandDescriptor> GetEnumerator()
        {
            yield return _descriptor;
            throw new InvalidOperationException(_secret);
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BrokenGuards : IEnumerable<KeyValuePair<string, string>>
    {
        private readonly string _secret;
        internal BrokenGuards(string secret) { _secret = secret; }
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
        {
            yield return new KeyValuePair<string, string>("ext.metadata", "1");
            throw new InvalidOperationException(_secret);
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
