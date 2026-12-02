using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Core.Runtime
{
    /// <summary>
    /// Isolates host-owned immediate/async lease admission from the macro
    /// interpreter. Ambiguous acquisition quarantines the registry before any
    /// later macro can observe the physical host. All errors are redacted.
    /// </summary>
    internal static class HostSessionLeaseBoundary
    {
        internal static async Task<HostSessionLeaseAcquisition> AcquireAsync(IExecutionHost host,
            CommandRegistry registry, RegistrySessionLease registryLease,
            RunCancellation cancellation, bool waitForHost, TimeSpan? maxWait,
            ExecutionTelemetry telemetry)
        {
            if (waitForHost && !(host is IAsyncExecutionSessionLease))
                return Failed("MM2-E-HOST-ASYNC-UNSUPPORTED",
                    "Host does not support asynchronous session admission");

            IDisposable? lease;
            using (var timeout = waitForHost && maxWait.HasValue
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token) : null)
            {
                if (timeout != null) timeout.CancelAfter(maxWait!.Value);
                try
                {
                    if (waitForHost)
                    {
                        telemetry.Record("HostAdmissionRequested");
                        lease = await ((IAsyncExecutionSessionLease)host).AcquireSessionAsync(
                            timeout?.Token ?? cancellation.Token).ConfigureAwait(false);
                    }
                    else lease = (host as IExecutionSessionLease)?.TryAcquireSession();
                }
                catch (OperationCanceledException ex) when (waitForHost &&
                    ex.CancellationToken == (timeout?.Token ?? cancellation.Token) &&
                    cancellation.Interruption() != null)
                {
                    return new HostSessionLeaseAcquisition(null, cancellation.Interruption());
                }
                catch (OperationCanceledException ex) when (waitForHost && timeout != null &&
                    ex.CancellationToken == timeout.Token && timeout.IsCancellationRequested)
                {
                    telemetry.Record("HostAdmissionTimedOut");
                    return Failed("MM2-E-HOST-ADMISSION-TIMEOUT",
                        "Host admission wait limit exceeded; execution did not start");
                }
                catch (Exception)
                {
                    // A throwing host may already have reserved a physical slot.
                    registry.ReportUnsafeCleanup(registryLease);
                    return new HostSessionLeaseAcquisition(null, cancellation.Interruption() ??
                        Fault("MM2-E-HOST-LEASE", "Host execution lease failed"));
                }
                // Noncooperative hosts can return null OR a lease after owner
                // cancellation, maintenance, overall budget or host-only timeout.
                // Never convert interrupted admission to BUSY/GRANTED and never
                // execute a callback with a late physical lease. Dispose first;
                // an ambiguous release must quarantine the registry.
                var interruption = cancellation.Interruption();
                bool hostTimedOut = timeout != null && timeout.IsCancellationRequested;
                if (interruption != null || hostTimedOut)
                {
                    try { lease?.Dispose(); }
                    catch (Exception)
                    {
                        registry.ReportUnsafeCleanup(registryLease);
                        return Failed("MM2-E-HOST-LEASE", "Late host lease release failed");
                    }
                    if (interruption != null)
                        return new HostSessionLeaseAcquisition(null, interruption);
                    telemetry.Record("HostAdmissionTimedOut");
                    return Failed("MM2-E-HOST-ADMISSION-TIMEOUT",
                        "Host admission wait limit exceeded; execution did not start");
                }
            }

            if (waitForHost && lease == null)
                return Failed("MM2-E-HOST-BUSY", "Host admission queue is full");
            if (!waitForHost && host is IExecutionSessionLease && lease == null)
                return Failed("MM2-E-HOST-BUSY", "Host is already executing a macro");
            if (waitForHost) telemetry.Record("HostAdmissionGranted");
            return new HostSessionLeaseAcquisition(lease, null);
        }

        private static HostSessionLeaseAcquisition Failed(string code, string message)
            => new HostSessionLeaseAcquisition(null, Fault(code, message));

        private static MacroRunResult Fault(string code, string message)
            => new MacroRunResult(MacroRunStatus.Faulted, MacroValue.Unit, code, message, null);
    }

    internal sealed class HostSessionLeaseAcquisition
    {
        internal HostSessionLeaseAcquisition(IDisposable? lease, MacroRunResult? error)
        {
            Lease = lease;
            Error = error;
        }
        internal IDisposable? Lease { get; }
        internal MacroRunResult? Error { get; }
    }
}
