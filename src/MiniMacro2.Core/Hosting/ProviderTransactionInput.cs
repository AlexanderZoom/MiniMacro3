using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Bounded, immutable staging of host-owned provider transaction inputs.</summary>
    internal static class ProviderTransactionInput
    {
        internal static CommandDescriptor[] SnapshotBatch(IEnumerable<CommandDescriptor> exports)
        {
            if (exports == null) throw new ArgumentNullException(nameof(exports));
            var batch = new List<CommandDescriptor>();
            string? providerId = null;
            string? version = null;
            foreach (var descriptor in ProviderInputSnapshot.Enumerated(
                exports, CommandRegistry.MaxCatalogCommands, nameof(exports)))
            {
                if (descriptor == null)
                    throw new ArgumentException("Provider exports cannot contain null", nameof(exports));
                if (providerId == null) { providerId = descriptor.ProviderId; version = descriptor.ProviderVersion; }
                if (descriptor.ProviderId != providerId || descriptor.ProviderVersion != version)
                    throw new ArgumentException("Batch must contain one provider and one version", nameof(exports));
                batch.Add(descriptor);
            }
            if (batch.Count == 0) throw new ArgumentException("Provider must export at least one command", nameof(exports));
            return batch.ToArray();
        }

        internal static CommandDescriptor[][] SnapshotProviders(
            IEnumerable<IEnumerable<CommandDescriptor>> providers, bool allowEmpty = false)
        {
            if (providers == null) throw new ArgumentNullException(nameof(providers));
            var batches = new List<CommandDescriptor[]>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int totalExports = 0;
            foreach (var provider in ProviderInputSnapshot.Enumerated(
                providers, CommandRegistry.MaxCatalogCommands, nameof(providers)))
            {
                var batch = SnapshotBatch(provider);
                // Bound the *staged* transaction before catalog validation/commit.
                // Otherwise thousands of individually valid provider batches could
                // allocate millions of descriptors before the 4096-export check.
                if (batch.Length > CommandRegistry.MaxCatalogCommands - totalExports)
                    throw new ArgumentException("Provider transaction exceeds catalog limit", nameof(providers));
                totalExports += batch.Length;
                if (!ids.Add(batch[0].ProviderId))
                    throw new ArgumentException("Duplicate provider in transaction: " + batch[0].ProviderId,
                        nameof(providers));
                batches.Add(batch);
            }
            if (batches.Count == 0 && !allowEmpty)
                throw new ArgumentException("At least one provider required", nameof(providers));
            return batches.ToArray();
        }

        internal static string[] SnapshotProviderIds(IEnumerable<string> providerIds, bool allowEmpty = false)
        {
            if (providerIds == null) throw new ArgumentNullException(nameof(providerIds));
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ProviderInputSnapshot.Enumerated(
                providerIds, CommandRegistry.MaxCatalogCommands, nameof(providerIds)))
            {
                ProviderIdentity.ValidateId(id, nameof(providerIds));
                if (ids.Count >= CommandRegistry.MaxCatalogCommands)
                    throw new ArgumentException("Too many providers in removal transaction", nameof(providerIds));
                if (!ids.Add(id))
                    throw new ArgumentException("Duplicate provider in removal transaction: " + id,
                        nameof(providerIds));
            }
            if (ids.Count == 0 && !allowEmpty)
                throw new ArgumentException("At least one provider required", nameof(providerIds));
            return ids.ToArray();
        }
    }
}
