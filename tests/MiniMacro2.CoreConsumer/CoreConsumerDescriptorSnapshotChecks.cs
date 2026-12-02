using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Core-only downstream app can trust immutable, validated plugin metadata.</summary>
internal static class CoreConsumerDescriptorSnapshotChecks
{
    internal static async Task RunAsync()
    {
        int invocations = 0;
        var types = new DivergentList<MacroValueKind>(MacroValueKind.String, MacroValueKind.Unit);
        var grants = new DivergentList<string>("network", "audio");
        var descriptor = new CommandDescriptor("external.snapshot", "1", "emit", "snapshot_emit",
            CommandKind.Action, 1, 1, "audio", (args, token) =>
            {
                invocations++;
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: types, additionalCapabilities: grants);
        types.Value = MacroValueKind.Number;
        grants.Value = "hardware";
        Require(types.EnumerationReads == 0 && grants.EnumerationReads == 0 &&
            descriptor.ArgumentTypes?[0] == MacroValueKind.String &&
            descriptor.Capabilities.SequenceEqual(new[] { "audio", "network" }),
            "untrusted list enumeration cannot alter an indexed descriptor snapshot");
        var registry = new CommandRegistry();
        registry.Register(descriptor);
        var compiled = new MacroCompiler().Compile("snapshot_emit 'hello'\n", registry);
        Require(compiled.Success && compiled.Program != null, "Core-only public plugin compile");
        var host = new ConsumerHost();
        var denied = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(denied.Status == MacroRunStatus.CapabilityMissing && invocations == 0,
            "immutable permission required before invoking external callback");
        host.Grants.Add("network");
        var allowed = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(allowed.Status == MacroRunStatus.Completed && invocations == 1,
            "immutable argument contract and permission permit invocation");
        try
        {
            _ = new CommandDescriptor("external.bad", "1", "emit", "bad_emit", CommandKind.Action,
                1, 1, "", (args, token) => Task.FromResult(MacroValue.Unit),
                argumentTypes: new DivergentList<MacroValueKind>(MacroValueKind.Unit, MacroValueKind.String));
            throw new InvalidOperationException("Invalid indexed type accepted");
        }
        catch (ArgumentException) { }
    }

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    private sealed class DivergentList<T> : IReadOnlyList<T>
    {
        internal T Value;
        private readonly T _enumerated;
        internal int EnumerationReads;
        internal DivergentList(T value, T enumerated) { Value = value; _enumerated = enumerated; }
        public int Count => 1;
        public T this[int index] => index == 0 ? Value : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<T> GetEnumerator()
        {
            EnumerationReads++;
            return ((IEnumerable<T>)new[] { _enumerated }).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ConsumerHost : IExecutionHost
    {
        internal readonly HashSet<string> Grants = new HashSet<string>(StringComparer.Ordinal) { "audio" };
        public IReadOnlyCollection<string> Capabilities => Grants;
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
    }
}
