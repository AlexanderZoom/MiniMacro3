namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Immutable host-facing snapshot of execution admission and provider revision.
    /// This is observational only; it is not an unload permit or a substitute for
    /// BeginMaintenanceAsync, because a new run can start immediately afterward.
    /// </summary>
    public sealed class ProviderActivitySnapshot
    {
        internal ProviderActivitySnapshot(int activeSessions, bool maintenanceActive, CatalogRevision revision,
            bool unsafeCleanup, bool isShutdown, int sessionLimit, long capacityRefusals,
            int admissionWaiters, long admissionWaitRefusals, int admissionWaiterLimit)
        {
            ActiveSessions = activeSessions;
            MaintenanceActive = maintenanceActive;
            Revision = revision;
            UnsafeCleanup = unsafeCleanup;
            IsShutdown = isShutdown;
            SessionLimit = sessionLimit;
            AvailableSessionSlots = System.Math.Max(0, sessionLimit - activeSessions);
            CapacityRefusals = capacityRefusals;
            PendingAdmissionWaiters = admissionWaiters;
            AdmissionWaitRefusals = admissionWaitRefusals;
            AdmissionWaiterLimit = admissionWaiterLimit;
        }
        public int ActiveSessions { get; }
        /// <summary>Configured host-owned upper bound for concurrent session leases.</summary>
        public int SessionLimit { get; }
        /// <summary>Observational free slots; not a reservation or admission guarantee.</summary>
        public int AvailableSessionSlots { get; }
        /// <summary>Number of saturated admission attempts, excluding maintenance and stale catalogs.</summary>
        public long CapacityRefusals { get; }
        /// <summary>Currently pending opt-in admission waits; observational only.</summary>
        public int PendingAdmissionWaiters { get; }
        /// <summary>Rejected wait registrations when the bounded queue was full.</summary>
        public long AdmissionWaitRefusals { get; }
        /// <summary>Maximum number of concurrent opt-in waiting sessions.</summary>
        public int AdmissionWaiterLimit { get; }
        public bool MaintenanceActive { get; }
        /// <summary>Terminal state; new sessions and catalog mutations are permanently disabled.</summary>
        public bool IsShutdown { get; }
        public CatalogRevision Revision { get; }
        /// <summary>Host cleanup failed; provider mutation is quarantined until explicit recovery.</summary>
        public bool UnsafeCleanup { get; }
    }
}
