using System;
using System.Threading;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>Separates owner/maintenance cancellation from the deadline while
    /// exposing one cooperative token to the execution and host callback layers.</summary>
    internal sealed class RunCancellation : IDisposable
    {
        private readonly CancellationToken _user;
        private readonly CancellationToken _deadline;
        private readonly CancellationToken _maintenance;
        private readonly Func<bool> _maintenanceRequested;
        private readonly CancellationTokenSource _linked;

        internal RunCancellation(CancellationToken user, CancellationToken deadline,
            CancellationToken maintenance, Func<bool> maintenanceRequested)
        {
            _user = user;
            _deadline = deadline;
            _maintenance = maintenance;
            _maintenanceRequested = maintenanceRequested ?? throw new ArgumentNullException(nameof(maintenanceRequested));
            _linked = CancellationTokenSource.CreateLinkedTokenSource(deadline, maintenance);
        }

        internal CancellationToken Token => _linked.Token;
        internal bool IsCancelled => _user.IsCancellationRequested || _maintenance.IsCancellationRequested
            || _maintenanceRequested();

        internal MacroRunResult? Interruption()
        {
            if (IsCancelled)
                return new MacroRunResult(MacroRunStatus.Cancelled, MacroValue.Unit,
                    "MM2-E-CANCELLED", "Execution cancelled", null);
            if (_deadline.IsCancellationRequested)
                return new MacroRunResult(MacroRunStatus.BudgetExceeded, MacroValue.Unit,
                    "MM2-E-TIME-BUDGET", "Execution time limit exceeded", null);
            return null;
        }

        public void Dispose() => _linked.Dispose();
    }
}
