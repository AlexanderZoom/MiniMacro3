using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Refused host-owned enumerables must not run after terminal close or during maintenance.</summary>
internal static class ProviderMutationAdmissionTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static CommandDescriptor Export(string name = "emit", string version = "1")
        => new CommandDescriptor("provider", version, name, name, CommandKind.Action,
            0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));

    private static void Reject<T>(Action action) where T : Exception
    {
        bool rejected = false;
        try { action(); }
        catch (T) { rejected = true; }
        Require(rejected, "Expected " + typeof(T).Name);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Terminal registry rejects every provider iterable without enumerating", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            CatalogRevision revision = registry.Snapshot().Revision;
            await registry.ShutdownAsync();
            var one = new Poison<CommandDescriptor>();
            var many = new Poison<IEnumerable<CommandDescriptor>>();
            var ids = new Poison<string>();
            Reject<RegistryShutdownException>(() => registry.RegisterProvider(one));
            Reject<RegistryShutdownException>(() => registry.RegisterProviders(many));
            Reject<RegistryShutdownException>(() => registry.ReplaceProviders(many));
            Reject<RegistryShutdownException>(() => registry.ReplaceCatalog(many));
            Reject<RegistryShutdownException>(() => registry.RemoveProviders(ids));
            Reject<RegistryShutdownException>(() => registry.ReplaceProvider("provider", one));
            Reject<RegistryShutdownException>(() => registry.ReplaceProviderIfVersion("provider", "1", one));
            Reject<RegistryShutdownException>(() => registry.TryReplaceCatalog(revision, many));
            Require(one.Enumerations == 0 && many.Enumerations == 0 && ids.Enumerations == 0,
                "No retired provider iterator may run after terminal shutdown");
        });

        await check("Exclusive maintenance rejects ordinary public provider enumeration", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var one = new Poison<CommandDescriptor>();
            var many = new Poison<IEnumerable<CommandDescriptor>>();
            var ids = new Poison<string>();
            var revision = registry.Snapshot().Revision;
            using (await registry.BeginMaintenanceAsync())
            {
                Reject<InvalidOperationException>(() => registry.RegisterProvider(one));
                Reject<InvalidOperationException>(() => registry.RegisterProviders(many));
                Reject<InvalidOperationException>(() => registry.ReplaceProviders(many));
                Reject<InvalidOperationException>(() => registry.ReplaceCatalog(many));
                Reject<InvalidOperationException>(() => registry.RemoveProviders(ids));
                Reject<InvalidOperationException>(() => registry.ReplaceProvider("provider", one));
                Reject<InvalidOperationException>(() => registry.ReplaceProviderIfVersion("provider", "1", one));
                Reject<InvalidOperationException>(() => registry.TryReplaceCatalog(revision, many));
            }
            Require(one.Enumerations == 0 && many.Enumerations == 0 && ids.Enumerations == 0,
                "Exclusive owner is the only permitted mutation path");
            var compiled = new MacroCompiler().Compile("emit\n", registry);
            Require(compiled.Success && compiled.Program != null, "Original provider must remain installed");
            Require((await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "Disposing maintenance should restore original provider");
        });

        await check("Stale optimistic revision does not enumerate external catalog", () =>
        {
            var registry = new CommandRegistry();
            var old = registry.Snapshot().Revision;
            registry.Register(Export());
            var poison = new Poison<IEnumerable<CommandDescriptor>>();
            Require(!registry.TryReplaceCatalog(old, poison) && poison.Enumerations == 0,
                "Superseded revision must reject without touching input");
            return Task.CompletedTask;
        });

        await check("Superseded provider version does not read retired plugin iterator", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export(version: "2"));
            var poison = new Poison<CommandDescriptor>();
            Reject<InvalidOperationException>(() => registry.ReplaceProviderIfVersion("provider", "1", poison));
            Reject<InvalidOperationException>(() => registry.ReplaceProviderIfVersion("missing", "2", poison));
            Require(poison.Enumerations == 0 && registry.Snapshot().Commands.Count == 1,
                "No callback or revision change on superseded version");
            return Task.CompletedTask;
        });

        await check("Disposed or shutdown maintenance lease cannot enumerate provider", async () =>
        {
            var registry = new CommandRegistry();
            var lease = await registry.BeginMaintenanceAsync();
            var old = registry.Snapshot().Revision;
            lease.Dispose();
            var poison = new Poison<IEnumerable<CommandDescriptor>>();
            Reject<ObjectDisposedException>(() => lease.TryReplaceCatalog(old, poison));
            Require(poison.Enumerations == 0, "Disposed lease must deny before enumeration");

            var active = await registry.BeginMaintenanceAsync();
            var shutdown = registry.ShutdownAsync();
            Require(!shutdown.IsCompleted, "Terminal close must wait for live maintenance lease");
            Reject<RegistryShutdownException>(() => active.TryReplaceCatalog(old, poison));
            Require(poison.Enumerations == 0, "Terminal close supersedes maintenance input");
            active.Dispose();
            await shutdown;
        });

        await check("Shutdown during provider iteration prevents publication and preserves catalog", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var old = registry.Snapshot();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IEnumerable<CommandDescriptor> SlowExports()
            {
                entered.TrySetResult(true);
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new TimeoutException("Test fixture was never released");
                yield return Export("new_emit");
            }
            var pending = Task.Run(() => registry.RegisterProvider(SlowExports()));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await registry.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { release.Set(); }
            bool rejected = false;
            try { await pending; }
            catch (RegistryShutdownException) { rejected = true; }
            Require(rejected && registry.Snapshot().Revision.Equals(old.Revision)
                && registry.Snapshot().Fingerprint == old.Fingerprint
                && !registry.Snapshot().TryGet("new_emit", out _),
                "Second admission check must prevent late callback publication");
        });

        await check("Maintenance started during provider iteration blocks late writer", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var old = registry.Snapshot();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IEnumerable<CommandDescriptor> SlowExports()
            {
                entered.TrySetResult(true);
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new TimeoutException("Test fixture was never released");
                yield return Export("new_emit");
            }
            var pending = Task.Run(() => registry.RegisterProvider(SlowExports()));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                using (await registry.BeginMaintenanceAsync())
                {
                    release.Set();
                    bool rejected = false;
                    try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
                    catch (InvalidOperationException) { rejected = true; }
                    Require(rejected, "Writer must not publish while owner has exclusive lease");
                }
            }
            finally { release.Set(); }
            Require(registry.Snapshot().Revision.Equals(old.Revision)
                && !registry.Snapshot().TryGet("new_emit", out _),
                "Maintenance must preserve original catalog through competing writer");
        });

        await check("Version change during delayed upgrade rejects stale plugin without new effects", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IEnumerable<CommandDescriptor> DelayedUpgrade()
            {
                entered.TrySetResult(true);
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new TimeoutException("Delayed upgrade fixture not released");
                yield return Export("delayed", "3");
            }
            var pending = Task.Run(() => registry.ReplaceProviderIfVersion("provider", "1", DelayedUpgrade()));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                registry.ReplaceProvider("provider", new[] { Export("current", "2") });
            }
            finally { release.Set(); }
            bool rejected = false;
            try { await pending.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && registry.Snapshot().Commands.Count == 1
                && registry.Snapshot().TryGet("current", out _)
                && !registry.Snapshot().TryGet("delayed", out _),
                "Final version guard must protect newer provider update");
        });

        await check("Revision change during catalog iteration refuses optimistic publication", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var old = registry.Snapshot().Revision;
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IEnumerable<IEnumerable<CommandDescriptor>> DelayedReload()
            {
                entered.TrySetResult(true);
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new TimeoutException("Delayed reload fixture not released");
                yield return new[] { Export("stale") };
            }
            var pending = Task.Run(() => registry.TryReplaceCatalog(old, DelayedReload()));
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                registry.Register(new CommandDescriptor("second", "1", "other", "other",
                    CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            }
            finally { release.Set(); }
            Require(!await pending.WaitAsync(TimeSpan.FromSeconds(3))
                && registry.Snapshot().Commands.Count == 2
                && registry.Snapshot().TryGet("other", out _)
                && !registry.Snapshot().TryGet("stale", out _),
                "A superseded revision must not replace concurrently registered providers");
        });

        await check("Null provider inputs retain argument errors without host callbacks", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var current = registry.Snapshot().Revision;
            Reject<ArgumentNullException>(() => registry.RegisterProvider(null!));
            Reject<ArgumentNullException>(() => registry.RegisterProviders(null!));
            Reject<ArgumentNullException>(() => registry.ReplaceProviders(null!));
            Reject<ArgumentNullException>(() => registry.ReplaceCatalog(null!));
            Reject<ArgumentNullException>(() => registry.RemoveProviders(null!));
            Reject<ArgumentNullException>(() => registry.ReplaceProvider("provider", null!));
            Reject<ArgumentNullException>(() => registry.ReplaceProviderIfVersion("provider", "1", null!));
            Reject<ArgumentNullException>(() => registry.TryReplaceCatalog(current, null!));
            Require(registry.Snapshot().Revision == current, "Invalid null inputs cannot change catalog");
            return Task.CompletedTask;
        });

        await check("Accepted indexed provider input still commits and executes", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export());
            var prior = registry.Snapshot().Revision;
            Require(registry.TryReplaceCatalog(prior, new[] { new[] { Export("updated") } }),
                "Valid transaction must be accepted");
            var program = new MacroCompiler().Compile("updated\n", registry);
            Require(program.Success && program.Program != null,
                "Valid transaction must expose updated provider");
            Require((await new MacroRuntime().RunAsync(program.Program!, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "Fresh provider runs after atomic update");
        });
    }

    private sealed class Poison<T> : IEnumerable<T>
    {
        internal int Enumerations;
        public IEnumerator<T> GetEnumerator()
        {
            Enumerations++;
            throw new InvalidOperationException("retired-plugin-callback-must-not-run");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
