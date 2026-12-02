using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Transaction-local catalog index. A bulk registration validates names, stable
    /// command IDs and provider versions in linear work rather than rebuilding the
    /// indexes for each one-command provider.
    /// </summary>
    internal sealed class ProviderCatalogBuilder
    {
        private readonly Dictionary<string, CommandDescriptor> _candidate;
        private readonly HashSet<string> _stableIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _versions = new Dictionary<string, string>(StringComparer.Ordinal);

        internal ProviderCatalogBuilder(Dictionary<string, CommandDescriptor> candidate)
        {
            _candidate = candidate;
            foreach (var existing in candidate.Values)
            {
                _stableIds.Add(StableKey(existing));
                _versions[existing.ProviderId] = existing.ProviderVersion;
            }
        }

        internal void Add(CommandDescriptor[] batch)
        {
            if (_candidate.Count > CommandRegistry.MaxCatalogCommands - batch.Length)
                throw new InvalidOperationException("Command catalog exceeds maximum exports");
            foreach (var descriptor in batch)
            {
                if (_candidate.TryGetValue(descriptor.SourceName, out var existing))
                    throw new InvalidOperationException("Command name collision: " + descriptor.SourceName
                        + " (" + existing.ProviderId + " vs " + descriptor.ProviderId + ")");
                if (!_stableIds.Add(StableKey(descriptor)))
                    throw new InvalidOperationException("Duplicate stable command ID: "
                        + descriptor.ProviderId + "/" + descriptor.CommandId);
                if (_versions.TryGetValue(descriptor.ProviderId, out var version)
                    && version != descriptor.ProviderVersion)
                    throw new InvalidOperationException("Conflicting versions of provider: " + descriptor.ProviderId);
                _versions[descriptor.ProviderId] = descriptor.ProviderVersion;
                _candidate.Add(descriptor.SourceName, descriptor);
            }
        }

        internal static void AddBatch(Dictionary<string, CommandDescriptor> candidate,
            CommandDescriptor[] batch) => new ProviderCatalogBuilder(candidate).Add(batch);

        internal static void AddBatches(Dictionary<string, CommandDescriptor> candidate,
            IEnumerable<CommandDescriptor[]> batches)
        {
            var builder = new ProviderCatalogBuilder(candidate);
            foreach (var batch in batches) builder.Add(batch);
        }

        private static string StableKey(CommandDescriptor descriptor)
            => descriptor.ProviderId + "\0" + descriptor.CommandId;
    }
}
