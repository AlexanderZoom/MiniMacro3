using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// The published provider catalog is an immutable revision-scoped value. A
/// constant stream of executions must not rehash every installed command, and
/// every mutation path must invalidate exactly the previous revision.
/// </summary>
internal static class CatalogSnapshotCacheTests
{
    private static CommandDescriptor Action(string provider, string version, string id,
        string name, Action? callback = null)
        => new CommandDescriptor(provider, version, id, name, CommandKind.Action, 0, 0, "",
            (_, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                callback?.Invoke();
                return Task.FromResult(MacroValue.Unit);
            });

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Empty registry publishes one immutable snapshot per revision", () =>
        {
            var registry = new CommandRegistry();
            var empty = registry.Snapshot();
            Require(ReferenceEquals(empty, registry.Snapshot()), "unchanged revision must share snapshot");
            Require(empty.Commands.Count == 0 && empty.Providers.Count == 0, "empty inventory");
            registry.RemoveProvider("never-installed");
            Require(ReferenceEquals(empty, registry.Snapshot()), "missing legacy removal is a no-op");
            registry.Register(Action("p", "1", "a", "signal"));
            var installed = registry.Snapshot();
            Require(!ReferenceEquals(empty, installed), "registration publishes new immutable value");
            Require(ReferenceEquals(installed, registry.Snapshot()), "new value is stable");
            Require(empty.Commands.Count == 0 && installed.Commands.Count == 1,
                "prior snapshot remains unchanged");
            return Task.CompletedTask;
        });

        await check("Direct provider removal invalidates cached binding and metadata", async () =>
        {
            var registry = new CommandRegistry();
            int invoked = 0;
            registry.Register(Action("p", "1", "a", "signal", () => invoked++));
            var snapshot = registry.Snapshot();
            var compiled = new MacroCompiler().Compile("signal\n", registry);
            Require(compiled.Success && compiled.Program != null, "original compile succeeds");
            Require((await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && invoked == 1, "original callback invoked");
            Require(ReferenceEquals(snapshot, registry.Snapshot()), "run did not replace inventory");
            registry.RemoveProvider("p");
            var empty = registry.Snapshot();
            Require(!ReferenceEquals(snapshot, empty) && empty.Commands.Count == 0,
                "legacy direct removal refreshes cache");
            Require(snapshot.Commands.Count == 1, "old inventory remains immutable");
            var denied = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Require(denied.Status == MacroRunStatus.CatalogMismatch && invoked == 1,
                "old compilation cannot execute after direct unload");
        });

        await check("Failed and stale transactions preserve cached snapshot", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var before = registry.Snapshot();
            var stale = new CommandRegistry().Snapshot().Revision;
            var changes = new ProviderCatalogChanges(
                new[] { new[] { Action("q", "1", "a", "next") } },
                Array.Empty<CommandDescriptor[]>(), Array.Empty<string>());
            Require(!registry.TryApplyChanges(stale, changes), "foreign revision denied");
            Require(ReferenceEquals(before, registry.Snapshot()), "stale transaction keeps cache");
            var collision = new ProviderCatalogChanges(
                new[] { new[] { Action("q", "1", "a", "signal") } },
                Array.Empty<CommandDescriptor[]>(), Array.Empty<string>());
            try
            {
                registry.TryApplyChanges(before.Revision, collision);
                throw new InvalidOperationException("collision was accepted");
            }
            catch (InvalidOperationException error) when (error.Message.StartsWith("Command name collision")) { }
            Require(ReferenceEquals(before, registry.Snapshot()), "failed transaction keeps cache");
            Require(registry.TryApplyChanges(before.Revision, changes), "valid transaction commits");
            var after = registry.Snapshot();
            Require(!ReferenceEquals(before, after) && after.Commands.Count == 2,
                "successful mixed change produces exactly one new inventory");
            return Task.CompletedTask;
        });

        await check("Catalog plan preview is side-effect free and commit refreshes once", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var first = registry.Snapshot();
            var change = new ProviderCatalogChanges(
                Array.Empty<CommandDescriptor[]>(),
                new[] { new[] { Action("p", "2", "a", "signal") } },
                Array.Empty<string>());
            Require(registry.TryPlanChanges(first.Revision, change, out var plan) && plan != null,
                "planning succeeds");
            Require(ReferenceEquals(first, registry.Snapshot()), "planning is not mutation");
            Require(registry.TryCommitPlan(plan!), "exact plan committed");
            var second = registry.Snapshot();
            Require(!ReferenceEquals(first, second) && second.Providers[0].ProviderVersion == "2",
                "committed plan refreshes version inventory");
            Require(!registry.TryCommitPlan(plan!), "stale plan is rejected");
            Require(ReferenceEquals(second, registry.Snapshot()), "failed replay leaves cache unchanged");
            return Task.CompletedTask;
        });

        await check("No-op guarded transaction retains identity and revision", () =>
        {
            var registry = new CommandRegistry();
            var empty = registry.Snapshot();
            var noChanges = new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                Array.Empty<CommandDescriptor[]>(), Array.Empty<string>());
            Require(registry.TryApplyChanges(empty.Revision, noChanges), "empty transaction succeeds");
            Require(ReferenceEquals(empty, registry.Snapshot()), "empty transaction retains cached identity");
            return Task.CompletedTask;
        });

        await check("Large catalog reuses one inventory across execution sessions", async () =>
        {
            var registry = new CommandRegistry();
            int called = 0;
            registry.RegisterProvider(Enumerable.Range(0, 1024).Select(i =>
                Action("many", "1", "id_" + i, "command_" + i, () => called++)));
            var catalog = registry.Snapshot();
            var compilation = new MacroCompiler().Compile("command_1023\n", registry);
            Require(compilation.Success && compilation.Program != null, "large compilation succeeds");
            for (int i = 0; i < 20; i++)
            {
                var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, new RecordingHost());
                Require(result.Status == MacroRunStatus.Completed, "execution " + i);
                Require(ReferenceEquals(catalog, registry.Snapshot()), "run must not rebuild catalog");
            }
            Require(called == 20, "all invocations dispatched once");
            Require(catalog.Commands.Count == 1024, "complete inventory remains stable");
        });

        await check("Equal fingerprints from different registries do not authorize callbacks", async () =>
        {
            var a = new CommandRegistry();
            var b = new CommandRegistry();
            a.Register(Action("p", "1", "a", "signal"));
            b.Register(Action("p", "1", "a", "signal"));
            Require(a.Snapshot().Fingerprint == b.Snapshot().Fingerprint,
                "same portable contract has same fingerprint");
            Require(a.Snapshot().Revision != b.Snapshot().Revision,
                "registry-scoped optimistic revisions differ");
            var compile = new MacroCompiler().Compile("signal\n", a);
            Require(compile.Success && compile.Program != null, "compile succeeds");
            var outcome = await new MacroRuntime().RunAsync(compile.Program!, b, new RecordingHost());
            Require(outcome.Status == MacroRunStatus.CatalogMismatch,
                "foreign registry cannot execute bound callback");
        });


        await check("Guarded unload and full reload each publish a fresh revision", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var first = registry.Snapshot();
            registry.RemoveProviderIfVersion("p", "1");
            var empty = registry.Snapshot();
            Require(!ReferenceEquals(first, empty) && empty.Commands.Count == 0,
                "guarded unload refreshes cached inventory");
            Require(registry.TryReplaceCatalog(empty.Revision, new[] {
                new[] { Action("p", "1", "a", "signal") }
            }), "full reload succeeds");
            var reloaded = registry.Snapshot();
            Require(reloaded.Fingerprint == first.Fingerprint && reloaded.Revision != first.Revision,
                "same metadata has same fingerprint but distinct callback revision");
            var old = new MacroCompiler().Compile("signal\n", registry);
            Require(old.Success && old.Program != null, "new compilation succeeds");
            Require((await new MacroRuntime().RunAsync(old.Program!, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "new callback executes after reload");
            Require(ReferenceEquals(reloaded, registry.Snapshot()), "execution did not change snapshot");
        });

        await check("Maintenance commit refreshes one immutable catalog after quiescence", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var before = registry.Snapshot();
            using (var maintenance = await registry.BeginMaintenanceAsync())
            {
                Require(ReferenceEquals(before, maintenance.Snapshot()), "lease shares published inventory");
                var changes = new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                    new[] { new[] { Action("p", "2", "a", "signal") } }, Array.Empty<string>());
                Require(maintenance.TryApplyChanges(before.Revision, changes), "maintained update commits");
                Require(!ReferenceEquals(before, maintenance.Snapshot()),
                    "maintained callback revision changes the cache");
                Require(ReferenceEquals(maintenance.Snapshot(), registry.Snapshot()),
                    "lease and public readers observe same catalog");
            }
            var next = registry.Snapshot();
            Require(next.Providers[0].ProviderVersion == "2" && ReferenceEquals(next, registry.Snapshot()),
                "catalog remains stable after maintenance ends");
        });

        await check("Public session leases reuse catalog and preserve immutable metadata", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var catalog = registry.Snapshot();
            for (int i = 0; i < 50; i++)
            {
                using var lease = registry.Acquire(catalog);
                Require(ReferenceEquals(catalog, registry.Snapshot()),
                    "session admission must not create a new published inventory");
                Require(catalog.Commands[0].ProviderVersion == "1", "metadata cannot mutate");
            }
            Require(registry.ActivitySnapshot().ActiveSessions == 0,
                "all session leases released after exercise");
            return Task.CompletedTask;
        });

        await check("Fingerprint remains stable across provider registration order", () =>
        {
            var first = new CommandRegistry();
            var second = new CommandRegistry();
            var a = Action("first", "1", "a", "alpha");
            var b = Action("second", "1", "b", "beta");
            first.Register(a);
            first.Register(b);
            second.Register(b);
            second.Register(a);
            Require(first.Snapshot().Fingerprint == second.Snapshot().Fingerprint,
                "portable fingerprint must not depend on dictionary insertion order");
            Require(first.Snapshot().Revision != second.Snapshot().Revision,
                "equivalent metadata is not equivalent permission to invoke");
            return Task.CompletedTask;
        });

        await check("Plan target fingerprint equals committed cached catalog", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "alpha"));
            var initial = registry.Snapshot();
            var changes = new ProviderCatalogChanges(
                new[] { new[] { Action("q", "1", "b", "beta") } },
                new[] { new[] { Action("p", "2", "a", "alpha") } },
                Array.Empty<string>());
            Require(registry.TryPlanChanges(initial.Revision, changes, out var plan) && plan != null,
                "prepare target preview");
            Require(registry.TryCommitPlan(plan!), "commit preview");
            Require(plan!.TargetFingerprint == registry.Snapshot().Fingerprint,
                "preview/commit hashes describe the same ordered descriptors");
            Require(registry.Snapshot().Providers.Count == 2,
                "public provider catalog reflects target state");
            return Task.CompletedTask;
        });

        await check("Snapshots remain internally consistent during parallel readers and updates", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "a", "signal"));
            var reader = Task.Run(() =>
            {
                for (int i = 0; i < 300; i++)
                {
                    var view = registry.Snapshot();
                    Require(view.Commands.Count == 1, "exactly one export at every revision");
                    Require(view.Providers.Count == 1, "exactly one provider at every revision");
                    Require(view.Commands[0].ProviderVersion == view.Providers[0].ProviderVersion,
                        "provider and export versions from same revision");
                }
            });
            for (int i = 0; i < 30; i++)
                registry.ReplaceProvider("p", new[] { Action("p", (i + 2).ToString(), "a", "signal") });
            await reader;
            Require(ReferenceEquals(registry.Snapshot(), registry.Snapshot()),
                "last published snapshot is stable");
        });
    }
}
