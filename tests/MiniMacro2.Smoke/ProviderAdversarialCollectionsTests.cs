using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Plugin-owned metadata must not leak exception text or partially publish a provider.</summary>
internal static class ProviderAdversarialCollectionsTests
{
    private const string Secret = "PLUGIN_SECRET_SHOULD_NEVER_ESCAPE";

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Hostile plugin indexed Count and indexer are redacted", () =>
        {
            foreach (bool countThrows in new[] { true, false })
            {
                Reject("argumentTypes", () => Descriptor(
                    types: new BrokenList<MacroValueKind>(MacroValueKind.String, countThrows)));
                Reject("additional", () => Descriptor(
                    grants: new BrokenList<string>("network", countThrows)));
            }
            return Task.CompletedTask;
        });

        await check("Hostile plugin batch enumeration fails without catalog mutation", async () =>
        {
            var registry = new CommandRegistry();
            int invoked = 0;
            registry.Register(Descriptor(invoked: () => invoked++));
            var before = registry.Snapshot();
            var compiled = new MacroCompiler().Compile("adv_send 'safe'\n", registry);
            Require(compiled.Success && compiled.Program != null, "baseline compiles");
            foreach (var phase in Enum.GetValues(typeof(FailurePhase)).Cast<FailurePhase>())
                Reject("exports", () => registry.ReplaceProvider("adversarial", new BrokenSequence<CommandDescriptor>(
                    Descriptor(), phase)));
            Require(ReferenceEquals(before, registry.Snapshot()), "failed iterators cannot change revision");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && invoked == 1,
                "original callback remains usable after rejected replacements");
        });

        await check("Hostile provider catalogs and removals are bounded and redacted", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Descriptor());
            var prior = registry.Snapshot();
            var batch = new[] { Descriptor() };
            foreach (var phase in Enum.GetValues(typeof(FailurePhase)).Cast<FailurePhase>())
            {
                Reject("providers", () => registry.TryReplaceCatalog(prior.Revision,
                    new BrokenSequence<IEnumerable<CommandDescriptor>>(batch, phase)));
                Reject("providerIds", () => new ProviderCatalogChanges(
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    new BrokenSequence<string>("adversarial", phase)));
            }
            Require(ReferenceEquals(prior, registry.Snapshot()), "catalog unchanged on hostile input");
            return Task.CompletedTask;
        });

        await check("Hostile transaction version guards cannot leak callback text", () =>
        {
            foreach (var phase in Enum.GetValues(typeof(FailurePhase)).Cast<FailurePhase>())
                Reject("expectedVersions", () => new ProviderCatalogChanges(
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    new[] { new[] { Descriptor() }.AsEnumerable() },
                    Array.Empty<string>(),
                    new BrokenSequence<KeyValuePair<string, string>>(
                        new KeyValuePair<string, string>("adversarial", "1"), phase)));
            return Task.CompletedTask;
        });

        await check("Unbounded hostile provider enumerator fails before any publication", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Descriptor());
            var baseline = registry.Snapshot();
            Reject("exports", () => registry.ReplaceProvider("adversarial",
                new BrokenSequence<CommandDescriptor>(Descriptor(), FailurePhase.Endless)));
            Require(ReferenceEquals(baseline, registry.Snapshot()), "oversized provider batch rejected atomically");
            return Task.CompletedTask;
        });

        await check("Valid indexed metadata and guarded provider transaction still execute", async () =>
        {
            var registry = new CommandRegistry();
            int invocations = 0;
            registry.Register(Descriptor(invoked: () => invocations++));
            var versioned = new ProviderCatalogChanges(
                Array.Empty<IEnumerable<CommandDescriptor>>(),
                new[] { new[] { Descriptor(invoked: () => invocations++) }.AsEnumerable() },
                Array.Empty<string>(),
                new[] { new KeyValuePair<string, string>("adversarial", "1") });
            Require(registry.TryApplyChanges(registry.Snapshot().Revision, versioned), "valid atomic replacement");
            var compilation = new MacroCompiler().Compile("adv_send 'okay'\n", registry);
            Require(compilation.Success && compilation.Program != null, "new contract compiles");
            var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed && invocations == 1,
                "valid host-independent plugin executes once");
        });
    }

    private static CommandDescriptor Descriptor(IReadOnlyList<MacroValueKind>? types = null,
        IReadOnlyList<string>? grants = null, Action? invoked = null)
        => new CommandDescriptor("adversarial", "1", "send", "adv_send", CommandKind.Action,
            1, 1, "", (args, token) =>
            {
                invoked?.Invoke();
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: types, additionalCapabilities: grants);

    private static void Reject(string parameter, Action action)
    {
        try { action(); }
        catch (ArgumentException ex) when (ex.ParamName == parameter &&
            !ex.ToString().Contains(Secret, StringComparison.Ordinal) && ex.InnerException == null)
        { return; }
        throw new InvalidOperationException("Adversarial metadata was accepted or disclosed");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private enum FailurePhase { GetEnumerator, MoveNext, Current, Dispose, Endless }

    private sealed class BrokenList<T> : IReadOnlyList<T>
    {
        private readonly T _value;
        private readonly bool _countThrows;
        internal BrokenList(T value, bool countThrows) { _value = value; _countThrows = countThrows; }
        public int Count => _countThrows ? throw new InvalidOperationException(Secret) : 1;
        public T this[int index] => throw new InvalidOperationException(Secret);
        public IEnumerator<T> GetEnumerator() => throw new InvalidOperationException("unexpected enumeration");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BrokenSequence<T> : IEnumerable<T>
    {
        private readonly T _value;
        private readonly FailurePhase _phase;
        internal BrokenSequence(T value, FailurePhase phase) { _value = value; _phase = phase; }
        public IEnumerator<T> GetEnumerator()
            => _phase == FailurePhase.GetEnumerator ? throw new InvalidOperationException(Secret)
                : new BrokenEnumerator(_value, _phase);
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class BrokenEnumerator : IEnumerator<T>
        {
            private readonly T _value;
            private readonly FailurePhase _phase;
            private int _step;
            internal BrokenEnumerator(T value, FailurePhase phase) { _value = value; _phase = phase; }
            public T Current => _phase == FailurePhase.Current
                ? throw new InvalidOperationException(Secret) : _value;
            object IEnumerator.Current => Current!;
            public bool MoveNext()
            {
                if (_phase == FailurePhase.MoveNext) throw new InvalidOperationException(Secret);
                if (_phase == FailurePhase.Endless) return true;
                return ++_step == 1;
            }
            public void Reset() => throw new NotSupportedException();
            public void Dispose()
            {
                if (_phase == FailurePhase.Dispose) throw new InvalidOperationException(Secret);
            }
        }
    }
}
