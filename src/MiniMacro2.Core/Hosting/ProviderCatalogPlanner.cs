using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Pure provider transition planning. Registry lock ownership, maintenance
    /// authorization, and publication remain with CommandRegistry. A plan binds
    /// both the immutable catalog revision and the provider lifecycle epoch.
    /// </summary>
    internal static class ProviderCatalogPlanner
    {
        internal static bool TryPrepare(CatalogRevision expected, Guid registryId,
            long catalogGeneration, ProviderMutationStamp stamp,
            Dictionary<string, CommandDescriptor> commands,
            ProviderCatalogChanges changes, out ProviderCatalogPlan? plan)
        {
            plan = null;
            if (!expected.Matches(registryId, catalogGeneration)) return false;
            if (!ProviderCatalogMutation.TryBuild(commands, changes, out var candidate)) return false;
            plan = new ProviderCatalogPlan(expected, stamp, commands, candidate, changes);
            return true;
        }

        internal static bool IsCurrent(ProviderCatalogPlan plan, Guid registryId,
            long catalogGeneration, ProviderMutationGeneration lifecycle)
            => plan.ExpectedRevision.Matches(registryId, catalogGeneration)
                && lifecycle.IsCurrent(plan.LifecycleStamp, catalogGeneration);
    }
}
