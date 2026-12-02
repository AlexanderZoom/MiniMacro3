using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent Core-only consumer tests for atomic host plugin catalog changes.</summary>
internal static class CoreConsumerCatalogChecks
{
    internal static async Task RunAsync()
    {
        // Host-only plugin lifecycle: reload upgrades/removes/adds in one catalog generation.
        var reloadRegistry = new CommandRegistry();
        var reloadEvents = new List<string>();
        CommandDescriptor ReloadAction(string provider, string version, string name, string message)
            => new CommandDescriptor(provider, version, "emit", name, CommandKind.Action, 0, 0, "",
                (arguments, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    reloadEvents.Add(message);
                    return Task.FromResult(MacroValue.Unit);
                });
        reloadRegistry.Register(ReloadAction("consumer.old", "1", "old_export", "OLD"));
        var oldReload = new MacroCompiler().Compile("old_export\n", reloadRegistry);
        Require(oldReload.Success, "compile old plugin");
        reloadRegistry.ReplaceCatalog(new[] {
            new[] { ReloadAction("consumer.one", "2", "first_export", "FIRST") },
            new[] { ReloadAction("consumer.two", "1", "second_export", "SECOND") }
        });
        Require((await new MacroRuntime().RunAsync(oldReload.Program!, reloadRegistry,
            new ConsumerHost(reloadEvents))).Status == MacroRunStatus.CatalogMismatch
            && reloadEvents.Count == 0, "old plugin callback cannot execute after reload");
        var reloaded = new MacroCompiler().Compile("first_export\nsecond_export\n", reloadRegistry);
        Require(reloaded.Success, "compile new provider catalog");
        var reloadHost = new ConsumerHost(reloadEvents);
        Require((await new MacroRuntime().RunAsync(reloaded.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.Completed && reloadEvents.SequenceEqual(new[] { "FIRST", "SECOND" }),
            "independent Core-only multi-provider reload");
        var reloadFingerprint = reloadRegistry.Snapshot().Fingerprint;
        try
        {
            reloadRegistry.ReplaceCatalog(new[] {
                new[] { ReloadAction("consumer.one", "3", "duplicate_export", "BAD") },
                new[] { ReloadAction("consumer.two", "2", "duplicate_export", "BAD") }
            });
            throw new Exception("Collision unexpectedly accepted");
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Command name collision")) { }
        Require(reloadRegistry.Snapshot().Fingerprint == reloadFingerprint,
            "failed Core-only reload keeps prior generation");
        reloadRegistry.RemoveProviders(new[] { "consumer.two" });
        Require((await new MacroRuntime().RunAsync(reloaded.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.CatalogMismatch, "unloaded callback cannot execute");
        var remaining = new MacroCompiler().Compile("first_export\n", reloadRegistry);
        Require(remaining.Success && reloadRegistry.Snapshot().Commands.Count == 1,
            "Core-only provider removal retains other exports");
        Require((await new MacroRuntime().RunAsync(remaining.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.Completed && reloadEvents.Last() == "FIRST", "remaining provider works");
        // Public optimistic transaction API is usable without Automation or FastFingers.
        var expected = reloadRegistry.Snapshot().Revision;
        var guarded = new ProviderCatalogChanges(
            new[] { new[] { ReloadAction("consumer.added", "1", "added_export", "ADDED") } },
            new[] { new[] { ReloadAction("consumer.one", "3", "updated_export", "UPDATED") } },
            Array.Empty<string>());
        Require(reloadRegistry.TryApplyChanges(expected, guarded), "Core-only mixed transaction");
        Require(!reloadRegistry.TryApplyChanges(expected,
            new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                Array.Empty<CommandDescriptor[]>(), new[] { "consumer.added" })),
            "stale host cannot remove new provider");
        var guardedProgram = new MacroCompiler().Compile("updated_export\nadded_export\n", reloadRegistry);
        Require(guardedProgram.Success, "compile Core-only updated exports");
        reloadEvents.Clear();
        Require((await new MacroRuntime().RunAsync(guardedProgram.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.Completed && reloadEvents.SequenceEqual(new[] { "UPDATED", "ADDED" }),
            "Core-only guarded transaction E2E");
        // Independently consume the public preview/commit API and detached inspector metadata.
        var planRevision = reloadRegistry.Snapshot().Revision;
        var planChange = new ProviderCatalogChanges(
            new[] { new[] { ReloadAction("consumer.planned", "1", "planned_export", "PLANNED") } },
            Array.Empty<CommandDescriptor[]>(), new[] { "consumer.added" },
            new[] { new KeyValuePair<string, string>("consumer.added", "1") });
        Require(reloadRegistry.TryPlanChanges(planRevision, planChange, out var plan) && plan != null,
            "Core-only catalog plan can be previewed");
        Require(plan!.Changes.Count == 2 && plan!.Providers.Any(p => p.ProviderId == "consumer.planned")
            && plan!.Providers.All(p => p.Commands.All(c => !string.IsNullOrWhiteSpace(c.SourceName))),
            "Core-only preview exposes sorted metadata");
        Require(reloadRegistry.Snapshot().Revision == planRevision,
            "Core-only plan has no mutation effects");
        Require(reloadRegistry.TryCommitPlan(plan!), "Core-only plan commit succeeds");
        Require(!reloadRegistry.TryCommitPlan(plan!), "Core-only stale plan cannot replay");
        Require(reloadRegistry.Snapshot().Providers.Any(p => p.ProviderId == "consumer.planned"),
            "Core-only immutable provider inventory is available");
        var plannedProgram = new MacroCompiler().Compile("planned_export\n", reloadRegistry);
        Require(plannedProgram.Success && plannedProgram.Program != null, "new planned command compiles");
        reloadEvents.Clear();
        Require((await new MacroRuntime().RunAsync(plannedProgram.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.Completed && reloadEvents.SequenceEqual(new[] { "PLANNED" }),
            "Core-only planned command E2E");
        var current = reloadRegistry.Snapshot().Revision;
        Require(reloadRegistry.TryReplaceCatalog(current, Array.Empty<CommandDescriptor[]>()),
            "Core-only guarded full unload");
        Require((await new MacroRuntime().RunAsync(guardedProgram.Program!, reloadRegistry, reloadHost)).Status
            == MacroRunStatus.CatalogMismatch, "guarded unload invalidates old compilation");
        // Host-exclusive quiescence is a Core-only API; no Automation assembly is loaded.
        var maintenanceRegistry = new CommandRegistry();
        var maintainedEvents = new List<string>();
        CommandDescriptor MaintenanceAction(string provider, string version, string name, string message)
            => new CommandDescriptor(provider, version, "emit", name, CommandKind.Action, 0, 0, "",
                (arguments, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    maintainedEvents.Add(message);
                    return Task.FromResult(MacroValue.Unit);
                });
        maintenanceRegistry.Register(MaintenanceAction("consumer.old", "1", "old_action", "OLD"));
        var oldProgram = new MacroCompiler().Compile("old_action\n", maintenanceRegistry);
        Require(oldProgram.Success, "compile original maintenance action");
        using var activeExecution = maintenanceRegistry.Acquire(maintenanceRegistry.Snapshot());
        using var abandon = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var draining = maintenanceRegistry.BeginMaintenanceAsync(abandon.Token);
        Require(!draining.IsCompleted, "maintenance waits for held Core-only callback lease");
        var refused = await new MacroRuntime().RunAsync(oldProgram.Program!, maintenanceRegistry,
            new ConsumerHost(maintainedEvents));
        Require(refused.Status == MacroRunStatus.Faulted
            && refused.ErrorCode == "MM2-E-CATALOG-MAINTENANCE" && maintainedEvents.Count == 0,
            "maintenance denies new Core-only macro execution without side effects");
        activeExecution.Dispose();
        using (var window = await draining.WaitAsync(TimeSpan.FromSeconds(3)))
        {
            var previous = window.Snapshot();
            var update = new ProviderCatalogChanges(
                new[] { new[] { MaintenanceAction("consumer.next", "1", "new_action", "NEW") } },
                Array.Empty<CommandDescriptor[]>(), new[] { "consumer.old" },
                new[] { new KeyValuePair<string, string>("consumer.old", "1") });
            Require(window.TryApplyChanges(previous.Revision, update), "Core-only maintenance update succeeds");
            Require(!window.TryApplyChanges(previous.Revision, update), "stale upgrade does not replay");
        }
        Require((await new MacroRuntime().RunAsync(oldProgram.Program!, maintenanceRegistry,
            new ConsumerHost(maintainedEvents))).Status == MacroRunStatus.CatalogMismatch,
            "old Core-only compiled macro invalidated after maintenance");
        var nextProgram = new MacroCompiler().Compile("new_action\n", maintenanceRegistry);
        Require(nextProgram.Success, "new Core-only export binds after maintenance");
        Require((await new MacroRuntime().RunAsync(nextProgram.Program!, maintenanceRegistry,
            new ConsumerHost(maintainedEvents))).Status == MacroRunStatus.Completed
            && maintainedEvents.SequenceEqual(new[] { "NEW" }), "new Core-only plugin callback executes");
        using (var exclusive = await maintenanceRegistry.BeginMaintenanceAsync())
        {
            var beforeClear = exclusive.Snapshot();
            Require(exclusive.TryReplaceCatalog(beforeClear.Revision,
                Array.Empty<IEnumerable<CommandDescriptor>>()),
                "Core-only host can atomically unload all providers after quiescence");
        }
        Require((await new MacroRuntime().RunAsync(nextProgram.Program!, maintenanceRegistry,
            new ConsumerHost(maintainedEvents))).Status == MacroRunStatus.CatalogMismatch
            && maintainedEvents.SequenceEqual(new[] { "NEW" }),
            "Core-only full unload rejects stale callbacks without effects");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
