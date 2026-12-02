using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Single validation path for direct transactions and preflight plans.</summary>
    internal static class ProviderCatalogMutation
    {
        internal static bool TryBuild(Dictionary<string, CommandDescriptor> current,
            ProviderCatalogChanges changes, out Dictionary<string, CommandDescriptor> candidate)
        {
            candidate = new Dictionary<string, CommandDescriptor>(current, StringComparer.Ordinal);
            if (changes.IsEmpty) return true;
            // Expected provider versions must be checked from the same registry snapshot
            // that is used for candidate validation; failure has no side effects.
            var installedVersions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var descriptor in current.Values)
                installedVersions[descriptor.ProviderId] = descriptor.ProviderVersion;
            foreach (var guard in changes.ExpectedVersions)
                if (!installedVersions.TryGetValue(guard.Key, out var actual) || actual != guard.Value)
                    return false;
            foreach (string id in changes.Removals) RemoveRequired(candidate, id);
            foreach (var batch in changes.Replacements) RemoveRequired(candidate, batch[0].ProviderId);
            var presentProviders = new HashSet<string>(candidate.Values.Select(x => x.ProviderId),
                StringComparer.Ordinal);
            foreach (var batch in changes.Additions)
                if (presentProviders.Contains(batch[0].ProviderId))
                    throw new InvalidOperationException("Cannot add an installed provider: " + batch[0].ProviderId);
            var builder = new ProviderCatalogBuilder(candidate);
            foreach (var batch in changes.Additions) builder.Add(batch);
            foreach (var batch in changes.Replacements) builder.Add(batch);
            return true;
        }

        /// <summary>Fail a delayed plugin upgrade/unload against the same catalog snapshot.</summary>
        internal static void RequireVersion(Dictionary<string, CommandDescriptor> current,
            string providerId, string expectedVersion, bool removal = false)
        {
            bool found = false;
            foreach (var descriptor in current.Values)
            {
                if (descriptor.ProviderId != providerId) continue;
                found = true;
                if (descriptor.ProviderVersion != expectedVersion)
                    throw new InvalidOperationException("Provider version changed; " + (removal ? "unload" : "replacement")
                        + " refused: " + providerId);
            }
            if (!found)
                throw new InvalidOperationException("Cannot " + (removal ? "remove" : "replace") + " a missing provider: " + providerId);
        }

        /// <summary>Legacy idempotent unload: no generation change for a missing provider.</summary>
        internal static bool TryRemove(Dictionary<string, CommandDescriptor> current,
            string providerId, out Dictionary<string, CommandDescriptor> candidate)
        {
            var names = current.Values.Where(x => x.ProviderId == providerId)
                .Select(x => x.SourceName).ToArray();
            if (names.Length == 0)
            {
                candidate = current; // never published when false
                return false;
            }
            candidate = new Dictionary<string, CommandDescriptor>(current, StringComparer.Ordinal);
            foreach (string name in names) candidate.Remove(name);
            return true;
        }

        internal static void RemoveRequired(Dictionary<string, CommandDescriptor> candidate, string providerId)
        {
            var names = candidate.Values.Where(x => x.ProviderId == providerId)
                .Select(x => x.SourceName).ToArray();
            if (names.Length == 0)
                throw new InvalidOperationException("Cannot remove a missing provider: " + providerId);
            foreach (var name in names) candidate.Remove(name);
        }
    }
}
