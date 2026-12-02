using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Core.Hosting
{
    public enum ProviderChangeKind { Added, Replaced, Removed }

    /// <summary>Callback-free summary of a single provider transition.</summary>
    public sealed class ProviderChangeInfo
    {
        internal ProviderChangeInfo(string providerId, ProviderChangeKind kind,
            string previousVersion, string nextVersion, int previousExports, int nextExports)
        {
            ProviderId = providerId;
            Kind = kind;
            PreviousVersion = previousVersion;
            NextVersion = nextVersion;
            PreviousExports = previousExports;
            NextExports = nextExports;
        }
        public string ProviderId { get; }
        public ProviderChangeKind Kind { get; }
        public string PreviousVersion { get; }
        public string NextVersion { get; }
        public int PreviousExports { get; }
        public int NextExports { get; }
    }

    /// <summary>
    /// Prevalidated host-owned catalog transaction. A plan cannot be edited and may
    /// only be committed against its originating revision and lifecycle epoch.
    /// Preview never invokes
    /// host callbacks, loads an assembly, or reserves a runtime session.
    /// </summary>
    public sealed class ProviderCatalogPlan
    {
        private readonly Dictionary<string, CommandDescriptor> _candidate;
        internal CatalogRevision ExpectedRevision { get; }
        internal ProviderMutationStamp LifecycleStamp { get; }
        internal bool IsEmpty { get; }
        internal Dictionary<string, CommandDescriptor> CopyCandidate()
            => new Dictionary<string, CommandDescriptor>(_candidate, StringComparer.Ordinal);

        internal ProviderCatalogPlan(CatalogRevision expected, ProviderMutationStamp lifecycleStamp,
            IReadOnlyDictionary<string, CommandDescriptor> before,
            Dictionary<string, CommandDescriptor> candidate, ProviderCatalogChanges changes)
        {
            ExpectedRevision = expected;
            LifecycleStamp = lifecycleStamp;
            IsEmpty = changes.IsEmpty;
            _candidate = new Dictionary<string, CommandDescriptor>(candidate, StringComparer.Ordinal);
            var oldGroups = before.Values.GroupBy(x => x.ProviderId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            var newGroups = candidate.Values.GroupBy(x => x.ProviderId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
            var transitions = new List<ProviderChangeInfo>();
            foreach (var batch in changes.Additions)
                transitions.Add(Transition(batch[0].ProviderId, ProviderChangeKind.Added,
                    oldGroups, newGroups));
            foreach (var batch in changes.Replacements)
                transitions.Add(Transition(batch[0].ProviderId, ProviderChangeKind.Replaced,
                    oldGroups, newGroups));
            foreach (var id in changes.Removals)
                transitions.Add(Transition(id, ProviderChangeKind.Removed,
                    oldGroups, newGroups));
            transitions.Sort((a, b) => StringComparer.Ordinal.Compare(a.ProviderId, b.ProviderId));
            Changes = Array.AsReadOnly(transitions.ToArray());
            Providers = ProviderCatalogView.Create(candidate.Values);
            TargetFingerprint = new CommandCatalog(candidate.Values, Guid.Empty, 0).Fingerprint;
        }
        private static ProviderChangeInfo Transition(string id, ProviderChangeKind kind,
            IReadOnlyDictionary<string, CommandDescriptor[]> oldGroups,
            IReadOnlyDictionary<string, CommandDescriptor[]> newGroups)
        {
            oldGroups.TryGetValue(id, out var oldExports);
            newGroups.TryGetValue(id, out var newExports);
            return new ProviderChangeInfo(id, kind,
                oldExports == null ? "" : oldExports[0].ProviderVersion,
                newExports == null ? "" : newExports[0].ProviderVersion,
                oldExports?.Length ?? 0, newExports?.Length ?? 0);
        }

        public IReadOnlyList<ProviderChangeInfo> Changes { get; }
        public IReadOnlyList<CatalogProviderInfo> Providers { get; }
        public string TargetFingerprint { get; }
    }
}
