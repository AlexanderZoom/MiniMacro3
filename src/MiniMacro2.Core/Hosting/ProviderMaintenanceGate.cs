using System;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Admission/quiescence state, owned by exactly one CommandRegistry. Every
    /// state-changing method is called under that registry's lock. This class
    /// cannot modify providers; the registry owns all catalog transactions.
    /// </summary>
    internal sealed class ProviderMaintenanceGate
    {
        private CommandCatalogMaintenance? _lease;
        private TaskCompletionSource<bool>? _idle;

        internal bool Active => _lease != null;

        internal (CommandCatalogMaintenance Lease, Task Idle) Begin(CommandRegistry owner, int activeSessions)
        {
            if (_lease != null)
                throw new InvalidOperationException("Provider catalog maintenance is already active");
            var lease = new CommandCatalogMaintenance(owner);
            _lease = lease;
            if (activeSessions == 0) return (lease, Task.CompletedTask);
            _idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return (lease, _idle.Task);
        }

        internal bool End(CommandCatalogMaintenance lease)
        {
            if (!ReferenceEquals(_lease, lease)) return false;
            _lease = null;
            _idle = null;
            return true;
        }

        internal void SessionReleased(int activeSessions)
        {
            if (activeSessions == 0) _idle?.TrySetResult(true);
        }

        internal void EnsureWritable(int activeSessions)
        {
            if (_lease != null)
                throw new InvalidOperationException("Cannot mutate providers outside the active maintenance lease");
            if (activeSessions != 0)
                throw new InvalidOperationException("Cannot mutate providers while a session is active");
        }

        internal void EnsureOwner(CommandRegistry registry, CommandCatalogMaintenance lease, int activeSessions)
        {
            if (!ReferenceEquals(_lease, lease) || !lease.IsOwnedBy(registry))
                throw new ObjectDisposedException(nameof(CommandCatalogMaintenance));
            if (activeSessions != 0)
                throw new InvalidOperationException("Provider sessions still active");
        }

        /// <summary>Cancel the waiter, never the host-owned drain or provider lease.</summary>
        internal static Task WaitForQuiescenceAsync(Task idle, CancellationToken token)
            => AsyncDrainWait.WaitAsync(idle, token);

    }
}
