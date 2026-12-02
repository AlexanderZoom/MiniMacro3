using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// Lease transaction safety: disposal and catalog mutation must be a single
/// serialization boundary, including when host callbacks are slow or malicious.
/// </summary>
internal static class CoordinatedMaintenanceRaceTests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static CommandDescriptor Export(string version, string name)
        => new CommandDescriptor("update.tests", version, name, name,
            CommandKind.Action, 0, 0, "", (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(MacroValue.Unit);
            });

    private static ProviderCatalogChanges Replacement(CommandDescriptor next, string version)
        => new ProviderCatalogChanges(
            Array.Empty<IEnumerable<CommandDescriptor>>(),
            new[] { new[] { next } }, Array.Empty<string>(),
            new Dictionary<string, string> { [next.ProviderId] = version });

    private static IEnumerable<IEnumerable<CommandDescriptor>> BlockingCatalog(
        TaskCompletionSource<bool> entered, Task release)
    {
        entered.TrySetResult(true);
        // Intentionally block synchronously within a host-owned iterable to
        // expose any race with another thread disposing its maintenance lease.
        release.GetAwaiter().GetResult();
        yield return new[] { Export("2", "new_action") };
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("coordinated update preview and commit is atomic", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            registry.Register(Export("1", "old_action"));
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            var before = update.Snapshot();
            Require(update.TryPlanChanges(before.Revision,
                Replacement(Export("2", "new_action"), "1"), out var plan) && plan != null,
                "valid preview");
            Require(before.Revision == update.Snapshot().Revision, "preview no mutation");
            Require(update.TryCommitPlan(plan!), "planned changes committed");
            Require(!update.TryCommitPlan(plan!), "duplicate stale commit denied");
            Require(registry.ActivitySnapshot().MaintenanceActive &&
                host.AdmissionSnapshot.IsInMaintenance, "gates remain closed");
        });

        await check("coordinated update rejects stale and foreign plans", async () =>
        {
            var registry = new CommandRegistry();
            var other = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            other.Register(Export("1", "old_action"));
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, new MacroExtEventHost());
            Require(!update.TryPlanChanges(other.Snapshot().Revision,
                Replacement(Export("2", "new_action"), "1"), out var foreign) && foreign == null,
                "foreign revision refused");
            Require(update.TryPlanChanges(update.Snapshot().Revision,
                Replacement(Export("2", "new_action"), "1"), out var plan) && plan != null,
                "valid preview produced");
            var previous = update.Snapshot().Revision;
            Require(update.TryApplyChanges(previous,
                Replacement(Export("3", "third_action"), "1")), "different update committed");
            Require(!update.TryCommitPlan(plan!), "stale plan cannot undo update");
        });

        await check("coordinated update failed preview does not mutate catalog", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, new MacroExtEventHost());
            var revision = update.Snapshot().Revision;
            Require(!update.TryPlanChanges(revision,
                Replacement(Export("2", "new_action"), "unknown"), out var bad) && bad == null,
                "wrong provider guard rejected");
            Require(update.Snapshot().Revision == revision, "catalog untouched");
        });

        await check("coordinated update disposed handle rejects every operation", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var host = new MacroExtEventHost();
            var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            var before = update.Snapshot();
            Require(update.TryPlanChanges(before.Revision,
                Replacement(Export("2", "new_action"), "1"), out var plan) && plan != null,
                "valid plan obtained");
            update.Dispose();
            update.Dispose();
            int refused = 0;
            void MustThrow(Action operation)
            {
                try { operation(); }
                catch (ObjectDisposedException) { refused++; return; }
                throw new InvalidOperationException("disposed handle accepted an operation");
            }
            MustThrow(() => update.Snapshot());
            MustThrow(() => update.TryPlanChanges(before.Revision,
                Replacement(Export("2", "new_action"), "1"), out _));
            MustThrow(() => update.TryApplyChanges(before.Revision,
                Replacement(Export("2", "new_action"), "1")));
            MustThrow(() => update.TryCommitPlan(plan!));
            MustThrow(() => update.TryReplaceCatalog(before.Revision,
                Array.Empty<IEnumerable<CommandDescriptor>>()));
            Require(refused == 5 && !registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "both gates reopened exactly once");
        });

        await check("coordinated update disposal waits for in-flight replace", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var host = new MacroExtEventHost();
            var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            var revision = update.Snapshot().Revision;
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var commit = Task.Factory.StartNew(() => update.TryReplaceCatalog(revision,
                BlockingCatalog(entered, release.Task)), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var disposeStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var disposal = Task.Run(() =>
            {
                disposeStarted.TrySetResult(true);
                update.Dispose();
            });
            await disposeStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!disposal.IsCompleted && registry.ActivitySnapshot().MaintenanceActive &&
                host.AdmissionSnapshot.IsInMaintenance, "dispose cannot open gates during mutation");
            release.TrySetResult(true);
            Require(await commit.WaitAsync(TimeSpan.FromSeconds(4)), "commit succeeds under lease");
            await disposal.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "gates resumed after mutation");
            Require(registry.Snapshot().Revision != revision, "atomic change visible after release");
        });

        await check("core-only maintenance serializes disposal and enumerated replacement", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var lease = await registry.BeginMaintenanceAsync();
            var revision = lease.Snapshot().Revision;
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var commit = Task.Factory.StartNew(() => lease.TryReplaceCatalog(revision,
                BlockingCatalog(entered, release.Task)), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var disposeStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var disposal = Task.Run(() => { disposeStarted.TrySetResult(true); lease.Dispose(); });
            await disposeStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!disposal.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
                "core lease cannot close during mutation");
            release.TrySetResult(true);
            Require(await commit.WaitAsync(TimeSpan.FromSeconds(4)), "commit finished");
            await disposal.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive, "core gate reopened");
            try { lease.Snapshot(); throw new InvalidOperationException("disposed snapshot worked"); }
            catch (ObjectDisposedException) { }
        });

        await check("core maintenance lease preview is independent of Automation", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            using var lease = await registry.BeginMaintenanceAsync();
            var revision = lease.Snapshot().Revision;
            Require(lease.TryPlanChanges(revision,
                Replacement(Export("2", "new_action"), "1"), out var plan) && plan != null,
                "core consumer can plan");
            Require(lease.TryCommitPlan(plan!), "core consumer can commit");
            Require(!lease.TryCommitPlan(plan!), "core revision checked");
        });
        await check("coordinated update new callback runs after both gates reopen", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            int previousCalls = 0, nextCalls = 0;
            registry.Register(new CommandDescriptor("update.tests", "1", "old_action",
                "old_action", CommandKind.Action, 0, 0, "", (_, _) =>
                {
                    previousCalls++;
                    return Task.FromResult(MacroValue.Unit);
                }));
            var oldCompiled = new MacroCompiler().Compile("old_action\n", registry).Program!;
            using (var lease = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                var expected = lease.Snapshot().Revision;
                var newExport = new CommandDescriptor("update.tests", "2", "new_action",
                    "new_action", CommandKind.Action, 0, 0, "", (_, _) =>
                    {
                        nextCalls++;
                        return Task.FromResult(MacroValue.Unit);
                    });
                Require(lease.TryApplyChanges(expected, Replacement(newExport, "1")),
                    "provider replaced");
            }
            var stale = await new MacroRuntime().RunAsync(oldCompiled, registry, host);
            Require(stale.Status == MacroRunStatus.CatalogMismatch, "old program invalid");
            var compile = new MacroCompiler().Compile("new_action\n", registry);
            Require(compile.Success && compile.Program != null, "new program compiles");
            var result = await new MacroRuntime().RunAsync(compile.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && previousCalls == 0 &&
                nextCalls == 1, "only new provider callback invoked");
        });

        await check("core-only disposed maintenance handle rejects mutation and preview", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var lease = await registry.BeginMaintenanceAsync();
            var revision = lease.Snapshot().Revision;
            lease.Dispose();
            lease.Dispose();
            int refused = 0;
            void Refuse(Action call)
            {
                try { call(); }
                catch (ObjectDisposedException) { refused++; return; }
                throw new InvalidOperationException("disposed core maintenance lease accepted operation");
            }
            Refuse(() => lease.TryPlanChanges(revision,
                Replacement(Export("2", "new_action"), "1"), out _));
            Refuse(() => lease.TryApplyChanges(revision,
                Replacement(Export("2", "new_action"), "1")));
            Refuse(() => lease.TryReplaceCatalog(revision,
                Array.Empty<IEnumerable<CommandDescriptor>>()));
            Require(refused == 3 && !registry.ActivitySnapshot().MaintenanceActive,
                "core-only lease released without partial changes");
        });

        await check("coordinated update rejected transactions retain both gates", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var host = new MacroExtEventHost();
            using (var lease = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                var revision = lease.Snapshot().Revision;
                bool rejected = false;
                try
                {
                    lease.TryReplaceCatalog(revision, new[]
                    {
                        new[] { Export("2", "repeat") },
                        new[] { Export("3", "repeat") }
                    });
                }
                catch (ArgumentException) { rejected = true; }
                Require(rejected, "duplicate provider transaction must be rejected");
                Require(lease.Snapshot().Revision == revision,
                    "invalid transaction rolled back");
                Require(registry.ActivitySnapshot().MaintenanceActive &&
                    host.AdmissionSnapshot.IsInMaintenance, "both gates still held");
                Require(lease.TryReplaceCatalog(revision,
                    new[] { new[] { Export("2", "recovered") } }),
                    "valid transaction succeeds after rollback");
            }
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "both gates released");
        });

        await check("coordinated update can remove every provider without stale effects", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Export("1", "old_action"));
            var host = new MacroExtEventHost();
            using (var lease = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                var revision = lease.Snapshot().Revision;
                Require(lease.TryReplaceCatalog(revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>()), "empty catalog committed");
                Require(!lease.TryReplaceCatalog(revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>()), "stale revision denied");
            }
            var compiled = new MacroCompiler().Compile("old_action\n", registry);
            Require(!compiled.Success && compiled.Program == null,
                "removed command cannot compile after maintenance");
        });

    }
}
