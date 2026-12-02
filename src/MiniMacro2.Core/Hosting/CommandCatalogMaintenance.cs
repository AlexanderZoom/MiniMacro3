using System;
using System.Collections.Generic;
using System.Threading;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Exclusive host-owned provider update window. New macro sessions and ordinary
    /// catalog mutation are suspended until disposal. The host remains responsible
    /// for cancelling its own running macros before BeginMaintenanceAsync completes.
    /// No plugin DLL or callback is unloaded by this lease.
    /// </summary>
    public sealed class CommandCatalogMaintenance : IDisposable
    {
        private readonly object _sync = new object();
        private CommandRegistry? _owner;

        internal CommandCatalogMaintenance(CommandRegistry owner) { _owner = owner; }

        // Every catalog operation and disposal must hold the lease lock. The
        // registry takes its own lock only after this one, never in reverse.
        private CommandRegistry Owner => _owner
            ?? throw new ObjectDisposedException(nameof(CommandCatalogMaintenance));

        internal bool IsOwnedBy(CommandRegistry registry)
            => ReferenceEquals(Volatile.Read(ref _owner), registry);

        /// <summary>Read the current immutable catalog while new sessions are barred.</summary>
        public CommandCatalog Snapshot()
        {
            lock (_sync) return Owner.Snapshot();
        }

        /// <summary>
        /// Atomically apply validated add/replace/remove operations under the
        /// exclusive maintenance gate. Stale revisions or version guards return false.
        /// </summary>
        public bool TryApplyChanges(CatalogRevision expected, ProviderCatalogChanges changes)
        {
            lock (_sync) return Owner.ApplyMaintainedChanges(this, expected, changes);
        }

        /// <summary>Preview a provider transition without changing the current catalog.</summary>
        public bool TryPlanChanges(CatalogRevision expected, ProviderCatalogChanges changes,
            out ProviderCatalogPlan? plan)
        {
            lock (_sync) return Owner.TryPlanChanges(expected, changes, out plan);
        }

        /// <summary>Commit a prevalidated plan only in its original catalog and lifecycle epoch.</summary>
        public bool TryCommitPlan(ProviderCatalogPlan plan)
        {
            lock (_sync) return Owner.CommitMaintainedPlan(this, plan);
        }

        /// <summary>
        /// Atomically replace the entire provider catalog after all sessions drain.
        /// Invalid exports roll back; a stale revision returns false. Empty input
        /// explicitly removes all providers and invalidates old compiled programs.
        /// </summary>
        public bool TryReplaceCatalog(CatalogRevision expected,
            IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            lock (_sync) return Owner.ReplaceMaintainedCatalog(this, expected, providers);
        }

        /// <summary>Idempotently reopen the registry after in-flight mutations finish.</summary>
        public void Dispose()
        {
            lock (_sync)
            {
                var owner = _owner;
                if (owner == null) return;
                Volatile.Write(ref _owner, null);
                owner.EndMaintenance(this);
            }
        }
    }

    /// <summary>Catalog is deliberately closed to new runs during a plugin upgrade.</summary>
    internal sealed class CatalogMaintenanceException : InvalidOperationException
    {
        internal CatalogMaintenanceException()
            : base("Provider catalog is in maintenance; retry when the host resumes execution") { }
    }
}
