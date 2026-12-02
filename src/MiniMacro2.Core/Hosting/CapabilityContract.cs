using System;
using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Validates and freezes provider capability requirements independently of runtime admission.</summary>
    internal static class CapabilityContract
    {
        private const int MaxCapabilities = 16;

        internal static IReadOnlyList<string> Freeze(string primary, IReadOnlyList<string>? additional)
        {
            // Read the bounded indexable contract once. Host/plugin collections can
            // change between Count and enumeration, so do not trust an enumerator
            // that can supply different or unbounded capability requirements.
            var frozenAdditional = additional == null ? Array.Empty<string>()
                : ProviderInputSnapshot.Indexed(additional, MaxCapabilities, nameof(additional));
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (primary.Length != 0) Add(required, primary, nameof(primary));
            foreach (string capability in frozenAdditional)
                Add(required, capability, nameof(additional));
            if (required.Count > MaxCapabilities)
                throw new ArgumentException("Too many required capabilities", nameof(additional));
            return Array.AsReadOnly(required.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        private static void Add(HashSet<string> required, string capability, string argument)
        {
            if (!CapabilityIdentifierContract.IsValid(capability))
                throw new ArgumentException("Invalid capability identifier", argument);
            if (!required.Add(capability))
                throw new ArgumentException("Duplicate capability requirement: " + capability, argument);
        }
    }
}
