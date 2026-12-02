using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Immutable host-authored catalog transaction: add new providers, replace
    /// installed providers, and remove retired providers in one commit. Inputs are
    /// fully snapshotted and validated before the registry is locked.
    /// </summary>
    public sealed class ProviderCatalogChanges
    {
        internal CommandDescriptor[][] Additions { get; }
        internal CommandDescriptor[][] Replacements { get; }
        internal string[] Removals { get; }
        internal IReadOnlyDictionary<string, string> ExpectedVersions { get; }
        internal bool IsEmpty => Additions.Length == 0 && Replacements.Length == 0 && Removals.Length == 0;

        public ProviderCatalogChanges(IEnumerable<IEnumerable<CommandDescriptor>> additions,
            IEnumerable<IEnumerable<CommandDescriptor>> replacements, IEnumerable<string> removals,
            IEnumerable<KeyValuePair<string, string>>? expectedVersions = null)
        {
            Additions = ProviderTransactionInput.SnapshotProviders(additions, allowEmpty: true);
            Replacements = ProviderTransactionInput.SnapshotProviders(replacements, allowEmpty: true);
            Removals = ProviderTransactionInput.SnapshotProviderIds(removals, allowEmpty: true);
            var guards = new Dictionary<string, string>(StringComparer.Ordinal);
            if (expectedVersions != null)
                foreach (var guard in ProviderInputSnapshot.Enumerated(
                    expectedVersions, CommandRegistry.MaxCatalogCommands, nameof(expectedVersions)))
                {
                    ProviderIdentity.ValidateId(guard.Key, nameof(expectedVersions));
                    ProviderIdentity.ValidateVersion(guard.Value, nameof(expectedVersions));
                    if (guards.Count >= CommandRegistry.MaxCatalogCommands || guards.ContainsKey(guard.Key))
                        throw new ArgumentException("Duplicate or excessive provider version guard", nameof(expectedVersions));
                    guards.Add(guard.Key, guard.Value);
                }
            ExpectedVersions = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(guards);

            int staged = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var batch in Additions)
            {
                staged = Reserve(staged, batch.Length);
                if (!ids.Add(batch[0].ProviderId)) throw new ArgumentException("Provider appears in multiple operations");
            }
            foreach (var batch in Replacements)
            {
                staged = Reserve(staged, batch.Length);
                if (!ids.Add(batch[0].ProviderId)) throw new ArgumentException("Provider appears in multiple operations");
            }
            foreach (string id in Removals)
                if (!ids.Add(id)) throw new ArgumentException("Provider appears in multiple operations");
            foreach (string id in guards.Keys)
                if (!ids.Contains(id))
                    throw new ArgumentException("Version guard must target a replacement or removal", nameof(expectedVersions));
        }

        private static int Reserve(int staged, int additional)
        {
            if (additional > CommandRegistry.MaxCatalogCommands - staged)
                throw new ArgumentException("Combined provider transaction exceeds catalog limit");
            return staged + additional;
        }
    }
}
