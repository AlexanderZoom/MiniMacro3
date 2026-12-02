using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

/// <summary>External Core-only consumer proving plan lifecycle fencing across exclusive updates.</summary>
internal static class CoreConsumerPlanLifecycleChecks
{
    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidOperationException(reason);
    }

    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var invoked = 0;
        registry.Register(new CommandDescriptor("external", "1", "work", "work",
            CommandKind.Action, 0, 0, "", (args, token) =>
            {
                invoked++;
                return Task.FromResult(MacroValue.Unit);
            }));
        var unchanged = registry.Snapshot();
        var changes = new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
            Array.Empty<CommandDescriptor[]>(), new[] { "external" });
        Require(registry.TryPlanChanges(unchanged.Revision, changes, out var stale) && stale != null,
            "Core-only preview before exclusive maintenance");
        using (var window = await registry.BeginMaintenanceAsync())
        {
            Require(!window.TryCommitPlan(stale!),
                "Core-only stale plan cannot cross into maintenance lease");
            Require(window.TryPlanChanges(unchanged.Revision, changes, out var inside) && inside != null,
                "Core-only preview inside active maintenance lease");
            // Deliberately abandon the preview: the host could unload this plugin
            // after preparing the plan but before disposing its update window.
            Require(inside!.Changes.Count == 1, "plan remains inspectable");
            stale = inside;
        }
        Require(registry.Snapshot().Revision == unchanged.Revision,
            "Core-only exclusive maintenance alone does not mutate command revisions");
        Require(!registry.TryCommitPlan(stale!), "Core-only disposed-window plan cannot publish");
        Require(registry.TryPlanChanges(unchanged.Revision, changes, out var fresh) && fresh != null,
            "Core-only new preview after maintenance");
        Require(registry.TryCommitPlan(fresh!), "Core-only fresh plan commits");
        Require(registry.Snapshot().Commands.Count == 0 && invoked == 0,
            "Core-only stale delegates have not been invoked");
    }
}
