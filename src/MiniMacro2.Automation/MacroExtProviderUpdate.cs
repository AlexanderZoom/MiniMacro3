using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Exclusive update window for a registry and its MacroExt physical host.
    /// Registry admission closes first, optionally cancelling active macros;
    /// host admission then drains before any plugin callbacks may be unloaded.
    /// The owning application still unloads its DLLs and controls permissions.
    /// </summary>
    public sealed class MacroExtProviderUpdate : IDisposable
    {
        private readonly CommandCatalogMaintenance _catalog;
        private readonly HostSessionGateMaintenance _host;
        // Serialize every lease operation with disposal. Without this boundary a
        // transaction can pass EnsureOpen, lose the maintenance gates on another
        // thread, then enumerate/commit after the physical host has resumed.
        private readonly object _sync = new object();
        private bool _disposed;

        private MacroExtProviderUpdate(CommandCatalogMaintenance catalog,
            HostSessionGateMaintenance host)
        {
            _catalog = catalog;
            _host = host;
        }

        /// <summary>Drain running macros without cancelling them, then pause the host.</summary>
        public static Task<MacroExtProviderUpdate> BeginAsync(CommandRegistry registry,
            MacroExtEventHost host, CancellationToken cancellationToken = default)
            => BeginCoreAsync(registry, host, false, cancellationToken);

        /// <summary>
        /// Request cancellation of active macros, await provider callbacks and
        /// physical cleanup, then pause the host for an atomic catalog update.
        /// Noncooperative callbacks are never forcibly unloaded.
        /// </summary>
        public static Task<MacroExtProviderUpdate> BeginAndCancelAsync(CommandRegistry registry,
            MacroExtEventHost host, CancellationToken cancellationToken = default)
            => BeginCoreAsync(registry, host, true, cancellationToken);

        private static async Task<MacroExtProviderUpdate> BeginCoreAsync(CommandRegistry registry,
            MacroExtEventHost host, bool cancel, CancellationToken cancellationToken)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (host == null) throw new ArgumentNullException(nameof(host));
            cancellationToken.ThrowIfCancellationRequested();
            CommandCatalogMaintenance catalog = cancel
                ? await registry.BeginMaintenanceAndCancelAsync(cancellationToken).ConfigureAwait(false)
                : await registry.BeginMaintenanceAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var hostLease = await host.BeginAdmissionMaintenanceAsync(cancellationToken)
                    .ConfigureAwait(false);
                try
                {
                    // Acquiring the physical gate may have been delayed by an
                    // existing host session. Registry shutdown can begin while
                    // we await it, superseding the catalog lease. Never hand an
                    // already-terminal update window to the owning application.
                    cancellationToken.ThrowIfCancellationRequested();
                    if (registry.ActivitySnapshot().IsShutdown || host.AdmissionSnapshot.IsShutdown)
                        throw new RegistryShutdownException();
                    return new MacroExtProviderUpdate(catalog, hostLease);
                }
                catch
                {
                    hostLease.Dispose();
                    throw;
                }
            }
            catch
            {
                catalog.Dispose();
                throw;
            }
        }

        private void EnsureOpen()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(MacroExtProviderUpdate));
        }

        /// <summary>Read the immutable catalog while both admission gates are closed.</summary>
        public CommandCatalog Snapshot()
        {
            lock (_sync)
            {
                EnsureOpen();
                return _catalog.Snapshot();
            }
        }

        /// <summary>Preview a validated transaction within the exclusive update window.</summary>
        public bool TryPlanChanges(CatalogRevision expected, ProviderCatalogChanges changes,
            out ProviderCatalogPlan? plan)
        {
            lock (_sync)
            {
                EnsureOpen();
                return _catalog.TryPlanChanges(expected, changes, out plan);
            }
        }

        /// <summary>Apply a validated transaction without exposing partial providers.</summary>
        public bool TryApplyChanges(CatalogRevision expected, ProviderCatalogChanges changes)
        {
            lock (_sync)
            {
                EnsureOpen();
                return _catalog.TryApplyChanges(expected, changes);
            }
        }

        /// <summary>Commit a prevalidated plan against the expected catalog revision.</summary>
        public bool TryCommitPlan(ProviderCatalogPlan plan)
        {
            lock (_sync)
            {
                EnsureOpen();
                return _catalog.TryCommitPlan(plan);
            }
        }

        /// <summary>Replace all exports atomically, including an empty catalog.</summary>
        public bool TryReplaceCatalog(CatalogRevision expected,
            IEnumerable<IEnumerable<CommandDescriptor>> providers)
        {
            lock (_sync)
            {
                EnsureOpen();
                return _catalog.TryReplaceCatalog(expected, providers);
            }
        }

        /// <summary>
        /// Reopen the host, then the registry, after all in-flight lease methods
        /// complete. Calling twice is safe; no update may outlive disposal.
        /// </summary>
        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                try { _host.Dispose(); }
                finally { _catalog.Dispose(); }
            }
        }
    }
}
