using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Real session/admission handoff and atomic plugin lifecycle mock E2E.</summary>
internal static class ProviderCatalogMaintenanceTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static CommandDescriptor Action(string version, string sourceName, Action effect)
        => new CommandDescriptor("maintenance.plugin", version, sourceName, sourceName,
            CommandKind.Action, 0, 0, "", (values, token) =>
            {
                token.ThrowIfCancellationRequested();
                effect();
                return Task.FromResult(MacroValue.Unit);
            });

    private static ProviderCatalogChanges Replace(CommandDescriptor descriptor, string previousVersion)
        => new ProviderCatalogChanges(
            Array.Empty<IEnumerable<CommandDescriptor>>(),
            new[] { new[] { descriptor } }, Array.Empty<string>(),
            new Dictionary<string, string> { [descriptor.ProviderId] = previousVersion });

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success, "compilation failed: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Maintenance drains live callbacks before an atomic provider upgrade", async () =>
        {
            var registry = new CommandRegistry();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int oldEffects = 0, newEffects = 0;
            registry.Register(new CommandDescriptor("maintenance.plugin", "1", "slow", "slow",
                CommandKind.Action, 0, 0, "", async (values, token) =>
                {
                    entered.TrySetResult(true);
                    await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                    Interlocked.Increment(ref oldEffects);
                    return MacroValue.Unit;
                }));
            var previous = Compile("slow\n", registry);
            Require(registry.ActivitySnapshot().ActiveSessions == 0
                && !registry.ActivitySnapshot().MaintenanceActive, "initial activity counters");
            var host = new RecordingHost();
            using var executing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var running = new MacroRuntime().RunAsync(previous, registry, host,
                cancellationToken: executing.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            using var abortMaintenance = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var draining = registry.BeginMaintenanceAsync(abortMaintenance.Token);
            Require(!draining.IsCompleted, "maintenance must wait for active callback");
            var during = registry.ActivitySnapshot();
            Require(during.ActiveSessions == 1 && during.MaintenanceActive,
                "host observes one draining session");
            var denied = await new MacroRuntime().RunAsync(previous, registry, new RecordingHost());
            Require(denied.Status == MacroRunStatus.Faulted
                && denied.ErrorCode == "MM2-E-CATALOG-MAINTENANCE", "no new callbacks admitted");
            Require(!draining.IsCompleted, "maintenance cannot finish before cancellation");
            executing.Cancel();
            Require((await running.WaitAsync(TimeSpan.FromSeconds(3))).Status == MacroRunStatus.Cancelled,
                "running callback finished by cooperative cancellation");
            using (var window = await draining.WaitAsync(TimeSpan.FromSeconds(3)))
            {
                var current = window.Snapshot();
                Require(current.Providers.Count == 1 && current.Providers[0].ProviderVersion == "1",
                    "stable catalog after cancellation");
                var replacement = Replace(Action("2", "ready", () => newEffects++), "1");
                Require(window.TryApplyChanges(current.Revision, replacement), "replace after drain");
                Require(!window.TryApplyChanges(current.Revision, replacement), "replay rejected");
                Require(registry.Snapshot().Providers[0].ProviderVersion == "2", "version upgraded");
                var stillClosed = await new MacroRuntime().RunAsync(previous, registry, new RecordingHost());
                Require(stillClosed.ErrorCode == "MM2-E-CATALOG-MAINTENANCE",
                    "maintenance blocks execution even after version update");
                Require(oldEffects == 0 && newEffects == 0, "no leaked old callback or premature new callback");
            }
            Require(!registry.ActivitySnapshot().MaintenanceActive
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "admission reopened with no outstanding callbacks");
            Require((await new MacroRuntime().RunAsync(previous, registry, new RecordingHost())).Status
                == MacroRunStatus.CatalogMismatch, "old compiled macro rejected after reopen");
            var compiled = Compile("ready\n", registry);
            Require((await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && newEffects == 1, "new callback runs after reopen");
        });

        await check("Maintenance cancellation releases admission and preserves compiled callbacks", async () =>
        {
            var registry = new CommandRegistry();
            int performed = 0;
            registry.Register(Action("1", "work", () => performed++));
            var snapshot = registry.Snapshot();
            var program = Compile("work\n", registry);
            using var runningLease = registry.Acquire(snapshot);
            using var stop = new CancellationTokenSource();
            var draining = registry.BeginMaintenanceAsync(stop.Token);
            Require(!draining.IsCompleted, "held session lease blocks drain");
            var deny = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
            Require(deny.ErrorCode == "MM2-E-CATALOG-MAINTENANCE", "session admission closed");
            stop.Cancel();
            try
            {
                await draining;
                throw new Exception("cancelled maintenance unexpectedly succeeded");
            }
            catch (OperationCanceledException) { }
            Require(registry.Snapshot().Revision == snapshot.Revision, "no generation change on cancellation");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && performed == 1, "admission restored without unloading");
        });

        await check("Maintenance waits through host cleanup, not only user script completion", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("1", "work", () => { }));
            var initial = registry.Snapshot();
            var program = Compile("log \"before\"\n", registry);
            var host = new DelayedCleanupHost();
            var running = new MacroRuntime().RunAsync(program, registry, host);
            try
            {
                await host.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var draining = registry.BeginMaintenanceAsync(timeout.Token);
                Require(!draining.IsCompleted && registry.ActivitySnapshot().ActiveSessions == 1,
                    "callback lease held while host resource cleanup is pending");
                var denied = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
                Require(denied.ErrorCode == "MM2-E-CATALOG-MAINTENANCE",
                    "no run admitted while previous host is cleaning up");
                host.FinishCleanup.TrySetResult(true);
                Require((await running.WaitAsync(TimeSpan.FromSeconds(3))).Status == MacroRunStatus.Completed,
                    "host cleanup finished successfully");
                using var window = await draining.WaitAsync(TimeSpan.FromSeconds(3));
                Require(window.TryApplyChanges(initial.Revision, new ProviderCatalogChanges(
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    new[] { "maintenance.plugin" })), "unload after cleanup is safe");
            }
            finally { host.FinishCleanup.TrySetResult(true); }
        });

        await check("Maintenance ownership excludes competing catalog writers and windows", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("1", "work", () => { }));
            var before = registry.Snapshot();
            var window = await registry.BeginMaintenanceAsync();
            try
            {
                Reject(() => registry.Register(Action("3", "other", () => { })));
                Reject(() => registry.RemoveProvider("maintenance.plugin"));
                Reject(() => registry.ReplaceProvider("maintenance.plugin", new[] { Action("4", "go", () => { }) }));
                Reject(() => registry.TryCommitPlan(Plan(registry, before.Revision)));
                Reject(() => registry.TryApplyChanges(before.Revision,
                    Replace(Action("2", "ready", () => { }), "1")));
                try { await registry.BeginMaintenanceAsync(); throw new Exception("second owner accepted"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("already active")) { }
                var newPlan = Plan(registry, before.Revision);
                Require(window.TryCommitPlan(newPlan), "maintenance owner can commit preflight plan");
                Require(!window.TryCommitPlan(newPlan), "stale plan does not replay");
            }
            finally { window.Dispose(); window.Dispose(); }
            Require(registry.Snapshot().Providers.Count == 0, "planned provider removal committed");
            try { window.Snapshot(); throw new Exception("disposed maintenance handle used"); }
            catch (ObjectDisposedException) { }
            registry.Register(Action("1", "replacement", () => { }));
            Require(registry.Snapshot().Providers.Count == 1, "normal mutation after disposal");
        });

        await check("Maintenance version conflicts and invalid mixed updates are atomic", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("1", "work", () => { }));
            using var window = await registry.BeginMaintenanceAsync();
            var before = window.Snapshot();
            var stale = Replace(Action("2", "replacement", () => { }), "unexpected");
            Require(!window.TryApplyChanges(before.Revision, stale), "outdated version guard refused");
            var invalid = new ProviderCatalogChanges(
                new[] { new[] { Action("2", "work", () => { }) } },
                Array.Empty<IEnumerable<CommandDescriptor>>(), Array.Empty<string>());
            try
            {
                window.TryApplyChanges(before.Revision, invalid);
                throw new Exception("invalid provider collision was accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Cannot add an installed provider")) { }
            Require(window.Snapshot().Revision == before.Revision, "failed operations left generation intact");
            Require(window.Snapshot().Fingerprint == before.Fingerprint, "failed operations left callbacks intact");
        });

        await check("Exclusive maintenance supports full atomic catalog reload and rollback", async () =>
        {
            var registry = new CommandRegistry();
            int effects = 0;
            registry.Register(Action("1", "old", () => effects++));
            var oldProgram = Compile("old\n", registry);
            using (var window = await registry.BeginMaintenanceAsync())
            {
                var initial = window.Snapshot();
                var otherRegistry = new CommandRegistry();
                Require(!window.TryReplaceCatalog(otherRegistry.Snapshot().Revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>()), "foreign revision rejected");
                var collision = new IEnumerable<CommandDescriptor>[] {
                    new[] { Action("2", "same", () => effects += 10) },
                    new[] { new CommandDescriptor("different.plugin", "1", "other", "same",
                        CommandKind.Action, 0, 0, "", (values, token) =>
                            Task.FromResult(MacroValue.Unit)) }
                };
                try
                {
                    window.TryReplaceCatalog(initial.Revision, collision);
                    throw new Exception("colliding full reload accepted");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("collision")) { }
                Require(window.Snapshot().Revision == initial.Revision
                    && window.Snapshot().Fingerprint == initial.Fingerprint,
                    "failed full reload did not publish partial exports");
                Require(window.TryReplaceCatalog(initial.Revision,
                    new[] { new[] { Action("2", "new", () => effects += 10) } }),
                    "full reload committed while admission was closed");
                Require(!window.TryReplaceCatalog(initial.Revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>()), "stale full reload refused");
                Require(registry.ActivitySnapshot().MaintenanceActive
                    && registry.ActivitySnapshot().ActiveSessions == 0,
                    "admission stays closed throughout full reload");
            }
            Require((await new MacroRuntime().RunAsync(oldProgram, registry,
                new RecordingHost())).Status == MacroRunStatus.CatalogMismatch,
                "old macro invalidated before any side effect");
            var fresh = Compile("new\n", registry);
            Require((await new MacroRuntime().RunAsync(fresh, registry,
                new RecordingHost())).Status == MacroRunStatus.Completed && effects == 10,
                "new provider executes only after full reload window closes");
            using (var window = await registry.BeginMaintenanceAsync())
            {
                var beforeClear = window.Snapshot();
                Require(window.TryReplaceCatalog(beforeClear.Revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>()), "empty full reload unloads all providers");
            }
            Require(registry.Snapshot().Commands.Count == 0,
                "empty full reload publishes an empty catalog");
            Require((await new MacroRuntime().RunAsync(fresh, registry,
                new RecordingHost())).Status == MacroRunStatus.CatalogMismatch && effects == 10,
                "cleared provider callback is never invoked");
        });

        await check("Maintenance cancellation never revokes existing session leases", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("1", "old", () => { }));
            var snapshot = registry.Snapshot();
            using var oldSession = registry.Acquire(snapshot);
            using var cancel = new CancellationTokenSource();
            var pending = registry.BeginMaintenanceAsync(cancel.Token);
            Require(registry.ActivitySnapshot().ActiveSessions == 1
                && registry.ActivitySnapshot().MaintenanceActive, "barrier set while draining");
            cancel.Cancel();
            try { await pending; throw new Exception("cancelled wait completed normally"); }
            catch (OperationCanceledException) { }
            Require(registry.ActivitySnapshot().ActiveSessions == 1
                && !registry.ActivitySnapshot().MaintenanceActive,
                "cancelling maintenance reopens admission but does not revoke active leases");
            using var another = registry.Acquire(snapshot);
            Require(registry.ActivitySnapshot().ActiveSessions == 2,
                "new sessions can join after cancelled maintenance");
            Require(registry.Snapshot().Revision == snapshot.Revision,
                "cancelled maintenance does not mutate providers");
        });

        await check("Two running sessions must BOTH release before maintenance admits updates", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("1", "work", () => { }));
            var old = registry.Snapshot();
            var first = registry.Acquire(old);
            var second = registry.Acquire(old);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var waiting = registry.BeginMaintenanceAsync(stop.Token);
            Require(!waiting.IsCompleted, "two leases outstanding");
            first.Dispose();
            Require(!waiting.IsCompleted, "one remaining lease blocks maintenance");
            second.Dispose();
            using var window = await waiting.WaitAsync(TimeSpan.FromSeconds(3));
            Require(window.TryApplyChanges(old.Revision, Replace(Action("2", "new_work", () => { }), "1")),
                "safe replacement after both sessions drained");
        });
    }

    private sealed class DelayedCleanupHost : IExecutionHost, IExecutionCleanup
    {
        internal TaskCompletionSource<bool> CleanupEntered { get; }
            = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> FinishCleanup { get; }
            = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public async Task CleanupAsync(CancellationToken token)
        {
            CleanupEntered.TrySetResult(true);
            await FinishCleanup.Task.ConfigureAwait(false);
        }
    }

    private static ProviderCatalogPlan Plan(CommandRegistry registry, CatalogRevision revision)
    {
        var changes = new ProviderCatalogChanges(Array.Empty<IEnumerable<CommandDescriptor>>(),
            Array.Empty<IEnumerable<CommandDescriptor>>(), new[] { "maintenance.plugin" });
        Require(registry.TryPlanChanges(revision, changes, out var plan) && plan != null,
            "read-only planning allowed during maintenance");
        return plan!;
    }

    private static void Reject(Action action)
    {
        try { action(); throw new Exception("unsafe mutation accepted"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("maintenance")) { }
    }
}
