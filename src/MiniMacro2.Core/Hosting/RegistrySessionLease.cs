using System;
using System.Threading;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// A registry session remains leased through provider invocation and host cleanup.
    /// CancellationTokenSource disposal is deferred while its callbacks are running.
    /// </summary>
    internal sealed class RegistrySessionLease : IDisposable
    {
        private CommandRegistry? _owner;
        // Remains available while a cancellation callback is running even if
        // the runtime has already disposed its registry lease.
        private readonly CommandRegistry _registry;
        private readonly CancellationTokenSource _maintenanceCancellation = new CancellationTokenSource();
        private readonly object _cancellationGate = new object();
        private int _cancellationRequests;
        // Mark cancellation synchronously when maintenance closes admission.
        // The actual CancellationTokenSource.Cancel runs on a separate worker so
        // a blocking host callback cannot block the maintenance caller thread.
        private int _cancellationIntent;
        internal bool MaintenanceCancellationRequested => Volatile.Read(ref _cancellationIntent) != 0;
        internal void RequestCancellationIntent() => Volatile.Write(ref _cancellationIntent, 1);
        private bool _released;
        private Action? _releaseCompleted;

        internal RegistrySessionLease(CommandRegistry owner)
        {
            _owner = owner;
            _registry = owner;
        }
        internal CancellationToken CancellationToken => _maintenanceCancellation.Token;

        internal void RequestCancellation()
        {
            RequestCancellationIntent();
            lock (_cancellationGate)
            {
                if (_released) return;
                _cancellationRequests++;
            }
            try { _maintenanceCancellation.Cancel(); }
            catch (Exception)
            {
                // Quarantine before releasing the final callback lease; another
                // caller must not slip between drain and dispatcher observation.
                _registry.ReportUnsafeCancellation();
                throw;
            }
            finally
            {
                bool dispose;
                lock (_cancellationGate)
                {
                    _cancellationRequests--;
                    dispose = _released && _cancellationRequests == 0;
                }
                if (dispose) CompleteDeferredRelease();
            }
        }

        /// <summary>
        /// A session cannot be counted as drained until synchronous cancellation
        /// callbacks have returned. Cancellation callbacks may reenter the registry,
        /// so completion is invoked outside the cancellation and registry locks.
        /// </summary>
        internal void ReleaseCancellationResources(Action onCompleted)
        {
            if (onCompleted == null) throw new ArgumentNullException(nameof(onCompleted));
            bool finishNow;
            lock (_cancellationGate)
            {
                if (_released) throw new InvalidOperationException("Session released twice");
                _released = true;
                _releaseCompleted = onCompleted;
                finishNow = _cancellationRequests == 0;
            }
            if (finishNow) CompleteDeferredRelease();
        }

        private void CompleteDeferredRelease()
        {
            Action? completed;
            lock (_cancellationGate)
            {
                completed = _releaseCompleted;
                _releaseCompleted = null;
            }
            if (completed == null) return;
            try { _maintenanceCancellation.Dispose(); }
            finally { completed(); }
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release(this);
        }
    }
}
