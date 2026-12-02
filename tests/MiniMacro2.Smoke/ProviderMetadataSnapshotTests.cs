using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// A plugin owns the input lists but never the validated executable contract.
/// Inconsistent indexers/enumerators cannot smuggle unvalidated types or grants.
/// </summary>
internal static class ProviderMetadataSnapshotTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Invalid plugin metadata was accepted");
    }

    private static CommandDescriptor Descriptor(
        IReadOnlyList<MacroValueKind>? types = null, IReadOnlyList<string>? grants = null,
        Action? invoked = null)
        => new CommandDescriptor("snapshot.provider", "1", "send", "snapshot_send",
            CommandKind.Action, 1, 1, "audio", (values, token) =>
            {
                token.ThrowIfCancellationRequested();
                invoked?.Invoke();
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: types, additionalCapabilities: grants);

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Plugin argument types are frozen from bounded indexed metadata", () =>
        {
            var input = new SplitList<MacroValueKind>(
                new[] { MacroValueKind.String }, new[] { MacroValueKind.Unit });
            var descriptor = Descriptor(input);
            input.Replace(0, MacroValueKind.Number);
            Require(descriptor.ArgumentTypes?.Count == 1 &&
                descriptor.ArgumentTypes[0] == MacroValueKind.String &&
                input.IndexReads == 1 && input.EnumerationReads == 0,
                "validated immutable types must not use a divergent enumerator");
            return Task.CompletedTask;
        });

        await check("Invalid indexed type cannot hide behind a valid enumerator", () =>
        {
            foreach (var invalid in new[] { MacroValueKind.Unit, (MacroValueKind)919 })
            {
                var types = new SplitList<MacroValueKind>(
                    new[] { invalid }, new[] { MacroValueKind.String });
                Reject(() => Descriptor(types));
                Require(types.EnumerationReads == 0, "rejected data must come from indexed snapshot");
            }
            return Task.CompletedTask;
        });

        await check("Provider capabilities are frozen from bounded indexed metadata", () =>
        {
            var input = new SplitList<string>(new[] { "network" }, new[] { "audio" });
            var descriptor = Descriptor(grants: input);
            input.Replace(0, "hardware");
            Require(descriptor.Capabilities.SequenceEqual(new[] { "audio", "network" }) &&
                input.IndexReads == 1 && input.EnumerationReads == 0,
                "secondary permission must not be omitted by inconsistent enumerator");
            return Task.CompletedTask;
        });

        await check("Invalid indexed permission cannot hide behind an innocuous enumerator", () =>
        {
            foreach (string invalid in new[] { "bad name", "bad\nname", "\uD800", new string('x', 257) })
            {
                var permissions = new SplitList<string>(new[] { invalid }, new[] { "network" });
                Reject(() => Descriptor(grants: permissions));
                Require(permissions.EnumerationReads == 0, "bad permission must be checked before registration");
            }
            return Task.CompletedTask;
        });

        await check("Malformed metadata cannot replace existing callbacks or catalog revision", async () =>
        {
            int calls = 0;
            var registry = new CommandRegistry();
            registry.Register(Descriptor(invoked: () => calls++));
            var before = registry.Snapshot();
            var compiled = new MacroCompiler().Compile("snapshot_send 'safe'\n", registry);
            Require(compiled.Success && compiled.Program != null, "compile pre-upgrade callback");
            Reject(() => registry.ReplaceProvider("snapshot.provider", new[] { Descriptor(
                types: new SplitList<MacroValueKind>(
                    new[] { MacroValueKind.String, MacroValueKind.Bool }, Array.Empty<MacroValueKind>())) }));
            Reject(() => registry.ReplaceProvider("snapshot.provider", new[] { Descriptor(
                grants: new SplitList<string>(new[] { "audio" }, new[] { "network" })) }));
            Reject(() => registry.ReplaceProvider("snapshot.provider", new[] { Descriptor(
                grants: new SplitList<string>(Enumerable.Range(0, 17)
                    .Select(i => "cap" + i).ToArray(), Array.Empty<string>())) }));
            Require(ReferenceEquals(before, registry.Snapshot()),
                "rejected replacement must retain immutable catalog and exact revision");
            var host = new RecordingHost();
            host.CapabilitySet.Add("audio");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && calls == 1,
                "compiled pre-upgrade callback survives rejected replacement");
        });

        await check("Indexed capability and type contracts govern runtime preflight and effects", async () =>
        {
            int callbacks = 0;
            var registry = new CommandRegistry();
            var types = new SplitList<MacroValueKind>(
                new[] { MacroValueKind.String }, new[] { MacroValueKind.Number });
            var capabilities = new SplitList<string>(new[] { "network" }, new[] { "hardware" });
            registry.Register(Descriptor(types, capabilities, () => callbacks++));
            types.Replace(0, MacroValueKind.Number);
            capabilities.Replace(0, "hardware");
            var compilation = new MacroCompiler().Compile("snapshot_send 'hello'\n", registry);
            Require(compilation.Success && compilation.Program != null, "typed plugin macro compiles");
            var host = new RecordingHost();
            host.CapabilitySet.Add("audio");
            var denied = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
            Require(denied.Status == MacroRunStatus.CapabilityMissing && callbacks == 0 &&
                host.Trace.Count == 0, "original network grant is required before effects");
            host.CapabilitySet.Add("network");
            var allowed = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
            Require(allowed.Status == MacroRunStatus.Completed && callbacks == 1,
                "original String argument type and grants remain executable");
        });
    }

    private sealed class SplitList<T> : IReadOnlyList<T>
    {
        private readonly T[] _indexed;
        private readonly T[] _enumerated;
        internal int IndexReads { get; private set; }
        internal int EnumerationReads { get; private set; }
        internal SplitList(T[] indexed, T[] enumerated)
        {
            _indexed = indexed;
            _enumerated = enumerated;
        }
        public int Count => _indexed.Length;
        public T this[int index]
        {
            get { IndexReads++; return _indexed[index]; }
        }
        internal void Replace(int index, T value) => _indexed[index] = value;
        public IEnumerator<T> GetEnumerator()
        {
            EnumerationReads++;
            return ((IEnumerable<T>)_enumerated).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
