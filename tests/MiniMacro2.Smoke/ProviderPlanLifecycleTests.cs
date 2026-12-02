using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Optimistic plans must never survive a plugin unloading/recovery epoch.</summary>
internal static class ProviderPlanLifecycleTests
{
    private static CommandDescriptor Action(string provider, string version, string name, Action effect)
        => new CommandDescriptor(provider, version, "stable", name, CommandKind.Action, 0, 0, "",
            (args, token) =>
            {
                token.ThrowIfCancellationRequested(); effect();
                return Task.FromResult(MacroValue.Unit);
            });

    private static ProviderCatalogChanges Remove(string id)
        => new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
            Array.Empty<CommandDescriptor[]>(), new[] { id });

    private static ProviderCatalogChanges Empty()
        => new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
            Array.Empty<CommandDescriptor[]>(), Array.Empty<string>());

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static ProviderCatalogPlan Plan(CommandRegistry registry, ProviderCatalogChanges change)
    {
        Require(registry.TryPlanChanges(registry.Snapshot().Revision, change, out var plan)
            && plan != null, "preview accepted");
        return plan!;
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Pre-maintenance plan cannot publish unloaded callback without a catalog change", async () =>
        {
            var registry = new CommandRegistry();
            var invokes = 0;
            registry.Register(Action("plugin", "1", "go", () => invokes++));
            var initial = registry.Snapshot();
            var plan = Plan(registry, Remove("plugin"));
            using (await registry.BeginMaintenanceAsync()) { }
            Require(registry.Snapshot().Revision == initial.Revision &&
                registry.Snapshot().Fingerprint == initial.Fingerprint, "maintenance did not change catalog");
            Require(!registry.TryCommitPlan(plan), "pre-maintenance plan rejected after lease release");
            var script = new MacroCompiler().Compile("go\n", registry);
            Require(script.Success, "original script still compiles");
            var run = await new MacroRuntime().RunAsync(script.Program!, registry, new RecordingHost());
            Require(run.Status == MacroRunStatus.Completed && invokes == 1,
                "rejected plan cannot remove valid callback");
        });

        await check("Pre-maintenance plan is rejected by exclusive maintenance owner", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            var prior = Plan(registry, Remove("plugin"));
            using var lease = await registry.BeginMaintenanceAsync();
            Require(!lease.TryCommitPlan(prior), "previous lifecycle plan blocked inside window");
            Require(registry.Snapshot().Commands.Count == 1, "provider remains installed");
        });

        await check("Plan created and committed inside the same exclusive lease succeeds", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            using (var lease = await registry.BeginMaintenanceAsync())
            {
                var plan = Plan(registry, Remove("plugin"));
                Require(lease.TryCommitPlan(plan), "same-window plan accepted");
                Require(!lease.TryCommitPlan(plan), "plan cannot replay");
            }
            Require(registry.Snapshot().Commands.Count == 0, "single committed removal");
        });

        await check("Uncommitted maintenance plan expires when its lease is disposed", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            ProviderCatalogPlan plan;
            using (await registry.BeginMaintenanceAsync()) plan = Plan(registry, Remove("plugin"));
            Require(!registry.TryCommitPlan(plan), "disposed-window plan invalid");
            Require(registry.Snapshot().Commands.Count == 1, "no stale unload after window");
        });

        await check("Even an empty preview expires across a lifecycle boundary", async () =>
        {
            var registry = new CommandRegistry();
            var emptyBefore = Plan(registry, Empty());
            using (await registry.BeginMaintenanceAsync()) { }
            Require(!registry.TryCommitPlan(emptyBefore), "old empty plan invalid");
            Require(registry.TryCommitPlan(Plan(registry, Empty())), "fresh empty plan allowed");
            Require(registry.Snapshot().Commands.Count == 0, "empty preview did not mutate");
        });

        await check("Canceled maintenance invalidates earlier previews after drain", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            var snapshot = registry.Snapshot();
            var plan = Plan(registry, Remove("plugin"));
            using var active = registry.Acquire(snapshot);
            using var cancellation = new CancellationTokenSource();
            var task = registry.BeginMaintenanceAsync(cancellation.Token);
            Require(!task.IsCompleted, "maintenance waits for live callback");
            cancellation.Cancel();
            try { await task; throw new InvalidOperationException("canceled maintenance granted"); }
            catch (OperationCanceledException) { }
            active.Dispose();
            Require(!registry.TryCommitPlan(plan), "cancellation still advances lifecycle");
            Require(registry.Snapshot().Commands.Count == 1, "no catalog changes");
        });

        await check("One registry's maintenance does not invalidate another's preview", async () =>
        {
            var first = new CommandRegistry();
            var second = new CommandRegistry();
            second.Register(Action("other", "1", "other_action", () => { }));
            var valid = Plan(second, Remove("other"));
            using (await first.BeginMaintenanceAsync()) { }
            Require(second.TryCommitPlan(valid), "independent plan still valid");
            Require(second.Snapshot().Commands.Count == 0, "independent commit performed");
        });

        await check("Terminal shutdown bars new plans but preserves immutable snapshots", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            var before = registry.Snapshot();
            var oldPlan = Plan(registry, Remove("plugin"));
            await registry.ShutdownAsync();
            try
            {
                registry.TryPlanChanges(before.Revision, Remove("plugin"), out _);
                throw new InvalidOperationException("terminal plan accepted");
            }
            catch (RegistryShutdownException) { }
            try
            {
                registry.TryCommitPlan(oldPlan);
                throw new InvalidOperationException("terminal commit accepted");
            }
            catch (RegistryShutdownException) { }
            Require(registry.Snapshot().Revision == before.Revision &&
                registry.Snapshot().Commands.Count == 1, "terminal snapshot remains readable");
        });

        await check("Multiple completed maintenance windows never revive an old preview", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "go", () => { }));
            var plan = Plan(registry, Remove("plugin"));
            for (var i = 0; i < 3; i++) using (await registry.BeginMaintenanceAsync()) { }
            Require(!registry.TryCommitPlan(plan), "old preview remains stale");
            Require(registry.TryCommitPlan(Plan(registry, Remove("plugin"))),
                "fresh preview works against unchanged catalog revision");
        });
    }
}
