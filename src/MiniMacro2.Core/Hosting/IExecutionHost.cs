using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>Optional per-session cleanup contract for held inputs and other leased resources.</summary>
    public interface IExecutionCleanup
    {
        Task CleanupAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional host contract for physical or otherwise exclusive resources.
    /// A null lease means another execution owns the host. Core retains the
    /// lease through cleanup, then disposes it even after a fault or cancellation.
    /// The host must not start side effects while granting the lease.
    /// </summary>
    public interface IExecutionSessionLease
    {
        IDisposable? TryAcquireSession();
    }

    /// <summary>
    /// Optional cooperative host-scoped FIFO admission. Hosts implementing this
    /// interface must also implement the immediate IExecutionSessionLease contract.
    /// Core uses this method only when WaitForHostCapacity is explicitly enabled.
    /// The host must honor cancellation and must not perform external effects
    /// while waiting for a lease. Return null for a full host queue.
    /// </summary>
    public interface IAsyncExecutionSessionLease : IExecutionSessionLease
    {
        Task<IDisposable?> AcquireSessionAsync(CancellationToken cancellationToken);
    }

    public interface IExecutionHost
    {
        IReadOnlyCollection<string> Capabilities { get; }
        Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken);
        Task LogAsync(string message, CancellationToken cancellationToken);
    }
}
