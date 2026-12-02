using System.Threading.Tasks;

namespace MiniMacro2.Core.Hosting
{
    /// <summary>
    /// Terminal registry admission state. The owning CommandRegistry lock protects
    /// every call. A cancelled shutdown waiter never reopens the registry.
    /// </summary>
    internal sealed class RegistryShutdownGate
    {
        private readonly TaskCompletionSource<bool> _drained =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool IsShutdown { get; private set; }
        internal Task Drained => _drained.Task;

        internal void Begin(int activeSessions, int pendingWaiters, bool maintenanceActive)
        {
            IsShutdown = true;
            Changed(activeSessions, pendingWaiters, maintenanceActive);
        }

        internal void Changed(int activeSessions, int pendingWaiters, bool maintenanceActive)
        {
            if (IsShutdown && activeSessions == 0 && pendingWaiters == 0 && !maintenanceActive)
                _drained.TrySetResult(true);
        }

        internal void EnsureOpen()
        {
            if (IsShutdown) throw new RegistryShutdownException();
        }
    }

    /// <summary>Terminal provider shutdown, distinct from temporary maintenance.</summary>
    public sealed class RegistryShutdownException : System.InvalidOperationException
    {
        public RegistryShutdownException()
            : base("Provider registry has permanently shut down") { }
    }
}
