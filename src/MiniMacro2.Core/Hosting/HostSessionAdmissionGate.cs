using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Reusable, host-owned FIFO concurrency gate. A host can delegate its
    /// IExecutionSessionLease and IAsyncExecutionSessionLease methods to this
    /// gate. It does not own the registry, callbacks, or physical cleanup.
    /// </summary>
    public sealed class HostSessionAdmissionGate
    {
        public const int MaximumConcurrentSessions = 4096;
        public const int MaximumPendingWaiters = 4096;
        private readonly object _sync = new object();
        private readonly LinkedList<Waiter> _waiters = new LinkedList<Waiter>();
        private readonly int _limit;
        private readonly int _waiterLimit;
        private int _active;
        private long _refusals;
        private bool _shutdown;
        private bool _maintenance;
        private HostSessionGateMaintenance? _maintenanceOwner;
        private TaskCompletionSource<bool>? _maintenanceDrained;
        private readonly TaskCompletionSource<bool> _shutdownDrained =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public HostSessionAdmissionGate(int maxConcurrentSessions, int maxPendingWaiters = 256)
        {
            if (maxConcurrentSessions <= 0 || maxConcurrentSessions > MaximumConcurrentSessions)
                throw new ArgumentOutOfRangeException(nameof(maxConcurrentSessions));
            if (maxPendingWaiters <= 0 || maxPendingWaiters > MaximumPendingWaiters)
                throw new ArgumentOutOfRangeException(nameof(maxPendingWaiters));
            _limit = maxConcurrentSessions;
            _waiterLimit = maxPendingWaiters;
        }

        /// <summary>
        /// Immediate, non-blocking acquisition. Never bypasses an older async
        /// waiter, even if the gate currently has an unclaimed free slot.
        /// </summary>
        public IDisposable? TryAcquire()
        {
            lock (_sync)
            {
                if (!_shutdown && !_maintenance && _active < _limit && _waiters.Count == 0)
                    return AdmitUnderLock();
                CountRefusalUnderLock();
                return null;
            }
        }

        /// <summary>
        /// Wait for the next host slot in FIFO order. A full pending queue
        /// returns null without acquiring resources. Cancellation removes the
        /// waiter and forwards an available slot to its successor.
        /// </summary>
        public async Task<IDisposable?> AcquireAsync(CancellationToken cancellationToken = default)
        {
            Waiter? waiter = null;
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Task ready;
                    lock (_sync)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_shutdown || _maintenance) return null;
                        if (_active < _limit &&
                            (_waiters.Count == 0 || ReferenceEquals(_waiters.First?.Value, waiter)))
                        {
                            if (waiter != null)
                            {
                                _waiters.Remove(waiter.Node!);
                                waiter.Node = null;
                                waiter = null;
                            }
                            var lease = AdmitUnderLock();
                            PulseUnderLock();
                            return lease;
                        }
                        if (waiter == null)
                        {
                            if (_waiters.Count >= _waiterLimit)
                            {
                                CountRefusalUnderLock();
                                return null;
                            }
                            waiter = new Waiter();
                            waiter.Node = _waiters.AddLast(waiter);
                        }
                        else waiter.RearmIfSignalled();
                        // Maintenance may have opened and closed before this
                        // continuation ran. Never await the already-completed
                        // wake signal when the slot is still occupied.
                        ready = waiter.Ready.Task;
                    }
                    // A registration only cancels this waiter's own completion.
                    // It cannot cancel an admitted session or another waiter.
                    // Capture the exact signal, not the mutable waiter or its
                    // next signal. An old cancellation registration may race a
                    // maintenance wake before it is disposed.
                    var pendingSignal = waiter!.Ready;
                    using (cancellationToken.Register(
                        () => pendingSignal.TrySetCanceled(cancellationToken)))
                        await ready.ConfigureAwait(false);
                }
            }
            finally
            {
                if (waiter != null)
                {
                    lock (_sync)
                    {
                        _waiters.Remove(waiter.Node!);
                        waiter.Node = null;
                        PulseUnderLock();
                    }
                }
            }
        }

        /// <summary>Informational snapshot, not an unload or admission permit.</summary>
        public HostSessionAdmissionSnapshot Snapshot()
        {
            lock (_sync)
                return new HostSessionAdmissionSnapshot(_active, _limit, _waiters.Count,
                    _waiterLimit, _refusals, _shutdown, _maintenance);
        }

        /// <summary>
        /// Temporarily suspend host admission and wait until every live lease and
        /// pre-existing queue waiter has finished. The returned exclusive lease
        /// keeps the gate paused until disposed; it does not unload resources or
        /// cancel running callbacks. Cancelling before acquisition safely resumes
        /// normal admission unless a permanent shutdown has intervened.
        /// </summary>
        public async Task<HostSessionGateMaintenance> BeginMaintenanceAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HostSessionGateMaintenance lease;
            Task drained;
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_shutdown)
                    throw new InvalidOperationException("Host admission gate has been shut down");
                if (_maintenance)
                    throw new InvalidOperationException("Host gate maintenance is already active");
                _maintenance = true;
                lease = new HostSessionGateMaintenance(this);
                _maintenanceOwner = lease;
                _maintenanceDrained = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                PulseUnderLock();
                drained = _maintenanceDrained.Task;
            }
            try
            {
                await WaitForShutdownAsync(drained, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                lock (_sync)
                {
                    if (_shutdown)
                        throw new InvalidOperationException("Host shutdown superseded maintenance");
                }
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        internal void EndMaintenance(HostSessionGateMaintenance lease)
        {
            lock (_sync)
            {
                // Only the owner-issued lease can resume the gate. A terminal
                // shutdown is never undone by disposing this maintenance lease.
                if (!ReferenceEquals(_maintenanceOwner, lease)) return;
                _maintenanceOwner = null;
                _maintenance = false;
                _maintenanceDrained = null;
                PulseUnderLock();
            }
        }

        /// <summary>
        /// Irreversibly stop new host admission, wake queued callers with null,
        /// and wait for every active lease and pending waiter to drain. Existing
        /// sessions are not cancelled or disposed: the host owns their cleanup.
        /// Cancelling this wait never reopens the gate or releases a live lease.
        /// </summary>
        public Task ShutdownAsync(CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _shutdown = true;
                PulseUnderLock();
            }
            return WaitForShutdownAsync(_shutdownDrained.Task, cancellationToken);
        }

        private static Task WaitForShutdownAsync(Task drained, CancellationToken token)
            => AsyncDrainWait.WaitAsync(drained, token);

        private IDisposable AdmitUnderLock()
        {
            _active++;
            return new SessionLease(this);
        }

        private void Release()
        {
            lock (_sync)
            {
                _active--;
                PulseUnderLock();
            }
        }

        private void PulseUnderLock()
        {
            if (_shutdown || _maintenance)
            {
                // Both maintenance and shutdown reject every queued caller;
                // no callback may begin while the host is being reconfigured.
                foreach (var waiter in _waiters) waiter.Ready.TrySetResult(true);
                if (_active == 0 && _waiters.Count == 0)
                {
                    // An exclusive maintenance lease may still be executing provider
                    // callbacks/catalog mutations after every session leaves.
                    if (_shutdown && _maintenanceOwner == null)
                        _shutdownDrained.TrySetResult(true);
                    _maintenanceDrained?.TrySetResult(true);
                }
            }
            else if (_active < _limit)
                _waiters.First?.Value.Ready.TrySetResult(true);
        }

        private void CountRefusalUnderLock()
        {
            if (_refusals < long.MaxValue) _refusals++;
        }

        private sealed class Waiter
        {
            internal TaskCompletionSource<bool> Ready { get; private set; } = NewSignal();
            internal LinkedListNode<Waiter>? Node;

            // All accesses occur under the host gate lock, serialized with
            // PulseUnderLock. A canceled/aborted maintenance interval may have
            // signalled this waiter even though no slot became available.
            internal void RearmIfSignalled()
            {
                if (Ready.Task.IsCompleted) Ready = NewSignal();
            }

            private static TaskCompletionSource<bool> NewSignal()
                => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class SessionLease : IDisposable
        {
            private HostSessionAdmissionGate? _owner;
            internal SessionLease(HostSessionAdmissionGate owner) { _owner = owner; }
            public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
        }
    }

    /// <summary>Immutable observation of a host-scoped FIFO gate.</summary>
    public sealed class HostSessionAdmissionSnapshot
    {
        internal HostSessionAdmissionSnapshot(int active, int limit, int waiting,
            int waiterLimit, long refusals, bool isShutdown, bool isInMaintenance)
        {
            ActiveSessions = active;
            SessionLimit = limit;
            PendingWaiters = waiting;
            WaiterLimit = waiterLimit;
            Refusals = refusals;
            IsShutdown = isShutdown;
            IsInMaintenance = isInMaintenance;
        }
        public bool IsShutdown { get; }
        /// <summary>Whether the gate is temporarily paused for exclusive maintenance.</summary>
        public bool IsInMaintenance { get; }
        public int ActiveSessions { get; }
        public int SessionLimit { get; }
        public int PendingWaiters { get; }
        public int WaiterLimit { get; }
        public long Refusals { get; }
    }
}
