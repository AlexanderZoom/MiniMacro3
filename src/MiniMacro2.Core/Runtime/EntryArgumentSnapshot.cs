using System;
using System.Collections.Generic;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>
    /// Takes a bounded, indexed copy of public entry arguments before acquiring
    /// any registry/host lease. An application-owned IReadOnlyList may have an
    /// inconsistent or unbounded enumerator; it is not an execution contract.
    /// </summary>
    internal static class EntryArgumentSnapshot
    {
        internal const int MaximumArguments = 16;

        internal static bool TryCapture(IReadOnlyList<MacroValue>? source,
            out IReadOnlyList<MacroValue> frozen)
        {
            frozen = Array.Empty<MacroValue>();
            if (source == null) return true;
            try
            {
                int count = source.Count;
                if (count < 0 || count > MaximumArguments) return false;
                var values = new MacroValue[count];
                for (int i = 0; i < count; i++)
                    values[i] = source[i];
                frozen = Array.AsReadOnly(values);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // No third-party collection exception text may reach run results.
                // A broken Count/indexer cannot authorize a host callback.
                return false;
            }
        }
    }
}
