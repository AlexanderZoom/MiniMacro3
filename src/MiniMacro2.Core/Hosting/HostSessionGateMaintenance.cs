using System;
using System.Threading;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Exclusive host admission pause. Obtained only after all earlier physical
    /// leases and waiters drain. Disposal reopens admission unless the host has
    /// subsequently begun irreversible shutdown. This lease does not grant
    /// permission to unload providers from a separate CommandRegistry.
    /// </summary>
    public sealed class HostSessionGateMaintenance : IDisposable
    {
        private HostSessionAdmissionGate? _owner;

        internal HostSessionGateMaintenance(HostSessionAdmissionGate owner) { _owner = owner; }

        /// <summary>Resume admission exactly once; safe after shutdown.</summary>
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndMaintenance(this);
        }
    }
}
