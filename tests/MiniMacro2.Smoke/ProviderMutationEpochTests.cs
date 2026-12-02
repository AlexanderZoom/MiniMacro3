using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Late plugin iterators cannot publish across an already-finished maintenance window.</summary>
internal static class ProviderMutationEpochTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static CommandDescriptor Export(string name, string id = "plugin", string version = "1")
        => new CommandDescriptor(id, version, name, name, CommandKind.Action,
            0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));

    private sealed class PausedSequence<T> : IEnumerable<T>, IDisposable
    {
        private readonly T[] _items;
        private readonly ManualResetEventSlim _resume = new ManualResetEventSlim();
        internal TaskCompletionSource<bool> Entered { get; } =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal PausedSequence(params T[] items) { _items = items; }
        public IEnumerator<T> GetEnumerator() => Enumerate().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private IEnumerable<T> Enumerate()
        {
            Entered.TrySetResult(true);
            if (!_resume.Wait(TimeSpan.FromSeconds(4)))
                throw new TimeoutException("Plugin enumerator was never released");
            foreach (var item in _items) yield return item;
        }
        internal void Continue() => _resume.Set();
        public void Dispose() => _resume.Dispose();
    }

    private static async Task DenyAfterMaintenance<T>(
        CommandRegistry registry, PausedSequence<T> items, Action<IEnumerable<T>> mutate,
        Func<CommandRegistry, bool> stillSafe)
    {
        Task pending = Task.Run(() => mutate(items));
        try
        {
            await items.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            // This window ends BEFORE the external enumerable is allowed to
            // return. There may be no catalog revision change at all.
            using (await registry.BeginMaintenanceAsync()) { }
        }
        finally { items.Continue(); }
        bool invalidated = false;
        try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("superseded"))
        {
            invalidated = true;
        }
        Require(invalidated, "A retired exporter must be rejected after completed maintenance");
        Require(stillSafe(registry), "A rejected exporter must not modify catalog or generation");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Maintenance epoch blocks a delayed single provider install", async () =>
        {
            var registry = new CommandRegistry();
            var revision = registry.Snapshot().Revision;
            using var exports = new PausedSequence<CommandDescriptor>(Export("late"));
            await DenyAfterMaintenance(registry, exports, registry.RegisterProvider,
                r => r.Snapshot().Revision == revision && r.Snapshot().Commands.Count == 0);
        });

        await check("Maintenance epoch blocks delayed multi-provider registration", async () =>
        {
            var registry = new CommandRegistry();
            using var providers = new PausedSequence<IEnumerable<CommandDescriptor>>(
                new[] { Export("late") });
            var revision = registry.Snapshot().Revision;
            await DenyAfterMaintenance(registry, providers, registry.RegisterProviders,
                r => r.Snapshot().Revision == revision && r.Snapshot().Commands.Count == 0);
        });

        await check("Maintenance epoch blocks delayed whole-catalog reload", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var providers = new PausedSequence<IEnumerable<CommandDescriptor>>(
                new[] { Export("late") });
            await DenyAfterMaintenance(registry, providers, registry.ReplaceCatalog,
                r => r.Snapshot().Revision == revision && r.Snapshot().TryGet("live", out _)
                     && !r.Snapshot().TryGet("late", out _));
        });

        await check("Maintenance epoch blocks delayed provider replacement", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var exports = new PausedSequence<CommandDescriptor>(Export("late", version: "2"));
            await DenyAfterMaintenance(registry, exports,
                e => registry.ReplaceProvider("plugin", e),
                r => r.Snapshot().Revision == revision && r.Snapshot().TryGet("live", out _));
        });

        await check("Maintenance epoch blocks delayed conditional provider replacement", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var exports = new PausedSequence<CommandDescriptor>(Export("late", version: "2"));
            await DenyAfterMaintenance(registry, exports,
                e => registry.ReplaceProviderIfVersion("plugin", "1", e),
                r => r.Snapshot().Revision == revision && r.Snapshot().TryGet("live", out _));
        });

        await check("Maintenance epoch blocks delayed multi-provider replacement", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var providers = new PausedSequence<IEnumerable<CommandDescriptor>>(
                new[] { Export("late", version: "2") });
            await DenyAfterMaintenance(registry, providers, registry.ReplaceProviders,
                r => r.Snapshot().Revision == revision && r.Snapshot().TryGet("live", out _));
        });

        await check("Maintenance epoch blocks delayed multi-provider removal", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var ids = new PausedSequence<string>("plugin");
            await DenyAfterMaintenance(registry, ids, registry.RemoveProviders,
                r => r.Snapshot().Revision == revision && r.Snapshot().TryGet("live", out _));
        });

        await check("Optimistic catalog transaction observes maintenance epoch without revision change", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("live"));
            var revision = registry.Snapshot().Revision;
            using var providers = new PausedSequence<IEnumerable<CommandDescriptor>>(
                new[] { Export("late") });
            var pending = Task.Run(() => registry.TryReplaceCatalog(revision, providers));
            try
            {
                await providers.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                using (await registry.BeginMaintenanceAsync()) { }
            }
            finally { providers.Continue(); }
            Require(!await pending.WaitAsync(TimeSpan.FromSeconds(3)),
                "Expired optimistic admission must return false after maintenance");
            Require(registry.Snapshot().Revision == revision && registry.Snapshot().TryGet("live", out _),
                "Rejected optimistic reload must preserve revision and callbacks");
        });

        await check("Concurrent direct catalog write invalidates stale snapshot without lost update", async () =>
        {
            var registry = new CommandRegistry();
            using var exports = new PausedSequence<CommandDescriptor>(Export("late"));
            Task pending = Task.Run(() => registry.RegisterProvider(exports));
            try
            {
                await exports.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                registry.Register(Export("current", "other"));
            }
            finally { exports.Continue(); }
            bool rejected = false;
            try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("superseded"))
            { rejected = true; }
            Require(rejected && registry.Snapshot().TryGet("current", out _)
                && !registry.Snapshot().TryGet("late", out _),
                "A concurrent commit must invalidate old plugin enumeration");
        });

        await check("New provider registration after completed maintenance succeeds and executes", async () =>
        {
            var registry = new CommandRegistry();
            using (await registry.BeginMaintenanceAsync()) { }
            registry.Register(Export("fresh"));
            var compilation = new MacroCompiler().Compile("fresh\n", registry);
            Require(compilation.Success && compilation.Program != null, "fresh binding after maintenance");
            var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed, "fresh callback after maintenance");
        });

        await check("Synchronous plugin iterator reentry through maintenance cannot resurrect provider", () =>
        {
            var registry = new CommandRegistry();
            var previous = registry.Snapshot().Revision;
            IEnumerable<CommandDescriptor> ReentrantExports()
            {
                using (registry.BeginMaintenanceAsync().GetAwaiter().GetResult()) { }
                yield return Export("resurrected");
            }
            bool rejected = false;
            try { registry.RegisterProvider(ReentrantExports()); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("superseded"))
            { rejected = true; }
            Require(rejected && registry.Snapshot().Revision == previous
                && !registry.Snapshot().TryGet("resurrected", out _),
                "Enumerator reentry cannot publish after closing its own maintenance window");
            return Task.CompletedTask;
        });

        await check("Independent registry maintenance does not invalidate another host catalog", async () =>
        {
            var first = new CommandRegistry();
            var second = new CommandRegistry();
            using var exports = new PausedSequence<CommandDescriptor>(Export("live"));
            var pending = Task.Run(() => first.RegisterProvider(exports));
            try
            {
                await exports.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                using (await second.BeginMaintenanceAsync()) { }
            }
            finally { exports.Continue(); }
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Require(first.Snapshot().TryGet("live", out _) && second.Snapshot().Commands.Count == 0,
                "Mutation epoch must be scoped to its own registry");
        });
    }
}
