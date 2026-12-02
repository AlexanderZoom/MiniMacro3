using System.Collections.Generic;
using System.Linq;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Registry-lock-owned inventory of active provider callback lifetimes.</summary>
    internal sealed class RegistrySessionTracker
    {
        private readonly HashSet<RegistrySessionLease> _active = new HashSet<RegistrySessionLease>();
        internal int Count => _active.Count;
        internal void Add(RegistrySessionLease lease) => _active.Add(lease);
        internal bool Remove(RegistrySessionLease lease) => _active.Remove(lease);
        internal bool Contains(RegistrySessionLease lease) => _active.Contains(lease);
        internal RegistrySessionLease[] Snapshot() => _active.ToArray();
    }
}
