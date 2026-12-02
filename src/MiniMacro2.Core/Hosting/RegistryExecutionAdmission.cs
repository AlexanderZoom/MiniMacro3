using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Per-registry, bounded session admission policy: immediate refusal, FIFO
    /// waiting, cancellation removal and stable counters. The owning registry
    /// supplies catalog validity and terminal lifecycle gates, all serialized
    /// using its existing lock. No plugin or host callback runs under the lock.
    /// </summary>
    internal sealed class RegistryExecutionAdmission
    {
        private readonly CommandRegistry _registry;
        private readonly object _gate;
        private readonly RegistrySessionTracker _sessions;
        private readonly RegistryAdmissionQueue _admission;
        private readonly int _limit;
        private long _capacityRefusals;

        internal RegistryExecutionAdmission(CommandRegistry registry, object gate,
            RegistrySessionTracker sessions, int limit, int maxWaiters)
        {
            _registry = registry;
            _gate = gate;
            _sessions = sessions;
            _admission = new RegistryAdmissionQueue(maxWaiters);
            _limit = limit;
        }

        // Read under the same registry lock as all writes.
        internal long CapacityRefusals => _capacityRefusals;
        internal int PendingCount => _admission.Count;
        internal int WaiterLimit => _admission.Limit;
        internal long WaiterRefusals => _admission.Refusals;

        // Only the CommandRegistry lock may publish capacity and lifecycle
        // transitions. This scheduler owns the FIFO queue and chooses the head.
        internal void PulseUnderLock(bool invalidatePending)
            => _admission.Pulse(invalidatePending, _sessions.Count < _limit);

        internal RegistrySessionLease AcquireExecution(CommandCatalog compiled)
        {
            if (compiled == null) throw new ArgumentNullException(nameof(compiled));
            lock (_gate)
            {
                _registry.EnsureExecutableCatalogUnderLock(compiled);
                // Existing queued callers own the next free slots. A newly
                // arriving immediate caller must never bypass the FIFO queue.
                if (_sessions.Count >= _limit || _admission.Count != 0)
                {
                    CountCapacityRefusalUnderLock();
                    throw new SessionCapacityExceededException();
                }
                return AdmitUnderLock();
            }
        }

        /// <summary>
        /// Optional, bounded FIFO asynchronous admission. Each waiter owns one
        /// queue position; a normal release wakes only its head, not every waiter.
        /// Cancellation removes a position and forwards any free slot to the next
        /// eligible waiter. Maintenance and unsafe host state wake all waiters so
        /// they can return a diagnostic before any provider callback begins.
        /// </summary>
        internal async Task<RegistrySessionLease> AcquireExecutionWhenAvailableAsync(
            CommandCatalog compiled, CancellationToken token)
        {
            if (compiled == null) throw new ArgumentNullException(nameof(compiled));
            RegistryAdmissionWaiter? waiter = null;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Task ready;
                    lock (_gate)
                    {
                        token.ThrowIfCancellationRequested();
                        _registry.EnsureExecutableCatalogUnderLock(compiled);
                        // The head owns first refusal of an available slot. New
                        // callers must join the tail even if capacity just freed.
                        if (_sessions.Count < _limit &&
                            (_admission.IsHead(waiter) || _admission.Count == 0))
                        {
                            if (waiter != null)
                            {
                                _admission.Remove(waiter);
                                waiter = null;
                            }
                            var lease = AdmitUnderLock();
                            _registry.PulseCapacityUnderLock();
                            return lease;
                        }
                        if (waiter == null)
                            waiter = _admission.Enqueue();
                        else
                            waiter.RearmIfSignalled();
                        ready = waiter.Ready.Task;
                    }
                    await ProviderMaintenanceGate.WaitForQuiescenceAsync(ready, token)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                if (waiter != null)
                {
                    lock (_gate)
                    {
                        _admission.Remove(waiter);
                        // If this waiter was already notified, the next one
                        // must inherit the available capacity after cancellation.
                        _registry.PulseCapacityUnderLock();
                    }
                }
            }
        }

        private RegistrySessionLease AdmitUnderLock()
        {
            var lease = new RegistrySessionLease(_registry);
            _sessions.Add(lease);
            return lease;
        }

        private void CountCapacityRefusalUnderLock()
        {
            if (_capacityRefusals < long.MaxValue) _capacityRefusals++;
        }
    }
}
