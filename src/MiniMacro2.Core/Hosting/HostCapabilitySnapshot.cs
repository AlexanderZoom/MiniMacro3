using System;
using System.Collections.Generic;
using System.Threading;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Takes a bounded, invocation-local view of a host's advertised capabilities.
    /// The public IReadOnlyCollection is application-owned; its Count, enumerator
    /// and entries must not be trusted to be consistent or finite. Re-snapshot at
    /// the actual command boundary so post-preflight revocation is observed.
    /// </summary>
    internal static class HostCapabilitySnapshot
    {
        internal const int MaximumCapabilities = 512;

        internal static HashSet<string> Capture(IExecutionHost host, CancellationToken token)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            token.ThrowIfCancellationRequested();
            var advertised = host.Capabilities ??
                throw new InvalidOperationException("Host capability catalog is missing");
            int count = advertised.Count;
            if (count < 0 || count > MaximumCapabilities)
                throw new InvalidOperationException("Host capability catalog exceeds its bound");

            var snapshot = new HashSet<string>(StringComparer.Ordinal);
            int seen = 0;
            foreach (var capability in advertised)
            {
                token.ThrowIfCancellationRequested();
                if (seen >= count || seen >= MaximumCapabilities)
                    throw new InvalidOperationException("Host capability catalog changed during inspection");
                if (!CapabilityIdentifierContract.IsValid(capability))
                    throw new InvalidOperationException("Invalid host capability identifier");
                if (!snapshot.Add(capability))
                    throw new InvalidOperationException("Duplicate host capability identifier");
                seen++;
            }
            token.ThrowIfCancellationRequested();
            if (seen != count)
                throw new InvalidOperationException("Host capability catalog changed during inspection");
            return snapshot;
        }
    }
}
