using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;

/// <summary>
/// End-to-end, headless tests for observation of live MacroExt callback drains.
/// An observer may cancel its own wait; it must neither release physical input
/// nor accidentally certify an unloading or maintenance boundary.
/// </summary>
internal static class MacroExtQuiescenceObserverTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static async Task Cancelled(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Cancelled observer incorrectly succeeded");
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt maintenance cancellation cannot dispose an outstanding async wait callback", async () =>
        {
            var host = new MacroExtEventHost();
            var callbackStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishCallback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (duration, token) =>
            {
                callbackStarted.TrySetResult(true);
                return finishCallback.Task;
            };
            var callback = host.WaitAsync(TimeSpan.FromMilliseconds(10), CancellationToken.None);
            try
            {
                await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
                using var stop = new CancellationTokenSource();
                var observer = host.BeginAdmissionMaintenanceAsync(stop.Token);
                Require(host.AdmissionSnapshot.IsInMaintenance && !observer.IsCompleted,
                    "Host maintenance must await the active asynchronous callback");
                stop.Cancel();
                await Cancelled(observer);
                Require(!host.AdmissionSnapshot.IsInMaintenance && !callback.IsCompleted,
                    "Cancelling maintenance must reopen admission but not complete or dispose the callback");
                finishCallback.TrySetResult(true);
                await callback.WaitAsync(TimeSpan.FromSeconds(4));
                using var admitted = host.TryAcquireSession();
                Require(admitted != null, "Admission resumes after cancelled maintenance and safe callback drain");
            }
            finally { finishCallback.TrySetResult(true); }
        });

        await check("MacroExt callback drain cancellation cannot reopen terminal shutdown", async () =>
        {
            var host = new MacroExtEventHost();
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (duration, token) =>
            {
                started.TrySetResult(true);
                return finish.Task;
            };
            var callback = host.WaitAsync(TimeSpan.FromMilliseconds(1), CancellationToken.None);
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
                using var stop = new CancellationTokenSource();
                var cancelledObserver = host.ShutdownAsync(stop.Token);
                var durableObserver = host.ShutdownAsync();
                Require(host.AdmissionSnapshot.IsShutdown && !durableObserver.IsCompleted,
                    "Both observers share terminal admission, but callback still blocks safe unload");
                stop.Cancel();
                await Cancelled(cancelledObserver);
                Require(host.AdmissionSnapshot.IsShutdown && host.TryAcquireSession() == null
                    && !callback.IsCompleted && !durableObserver.IsCompleted,
                    "Cancelling one observer neither reopens admission nor drains a live callback");
                finish.TrySetResult(true);
                await callback.WaitAsync(TimeSpan.FromSeconds(4));
                await durableObserver.WaitAsync(TimeSpan.FromSeconds(4));
                await host.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
                Require(host.AdmissionSnapshot.IsShutdown && host.TryAcquireSession() == null,
                    "Subsequent shutdown is idempotently terminal");
            }
            finally { finish.TrySetResult(true); }
        });

        await check("MacroExt input cleanup wait cancellation does not finish in-flight physical input", async () =>
        {
            var host = new MacroExtEventHost();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int inputCalls = 0;
            host.OnTypeText += text =>
            {
                Interlocked.Increment(ref inputCalls);
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(4)))
                    throw new InvalidOperationException("Mock input release timed out");
            };
            var input = Task.Run(() => host.TypeAsync("hello", CancellationToken.None));
            try
            {
                Require(entered.Wait(TimeSpan.FromSeconds(4)), "Input callback started");
                using var stop = new CancellationTokenSource();
                var observer = host.BeginAdmissionMaintenanceAsync(stop.Token);
                Require(host.AdmissionSnapshot.IsInMaintenance && !observer.IsCompleted,
                    "Physical input must block maintenance until its callback has finished");
                stop.Cancel();
                await Cancelled(observer);
                Require(!host.AdmissionSnapshot.IsInMaintenance && !input.IsCompleted && inputCalls == 1,
                    "Cancelled observer never finishes the physical input callback");
                release.Set();
                await input.WaitAsync(TimeSpan.FromSeconds(4));
                using var admitted = host.TryAcquireSession();
                Require(admitted != null && !host.HasPotentiallyHeldInput,
                    "Host is reusable only after real input callback completion");
            }
            finally { release.Set(); }
        });

        await check("MacroExt cancelled quiescence observer isolates another physical host", async () =>
        {
            var a = new MacroExtEventHost();
            var b = new MacroExtEventHost();
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            await Cancelled(a.BeginAdmissionMaintenanceAsync(stop.Token));
            using var independent = b.TryAcquireSession();
            Require(independent != null && !b.AdmissionSnapshot.IsShutdown
                && !b.AdmissionSnapshot.IsInMaintenance && !a.AdmissionSnapshot.IsInMaintenance,
                "Host instances own separate gates and cancellation state");
        });

        await check("MacroExt coordinated terminal shutdown closes both admission gates despite cancelled observer", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var catalogLease = registry.Acquire(registry.Snapshot());
            var hostLease = host.TryAcquireSession()
                ?? throw new InvalidOperationException("Physical mock host leased");
            try
            {
                using var stop = new CancellationTokenSource();
                var cancelledObserver = MacroExtProviderShutdown.ShutdownAsync(registry, host, stop.Token);
                Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                    "Coordinated shutdown closes both gates before awaiting either drain");
                stop.Cancel();
                await Cancelled(cancelledObserver);
                Require(registry.ActivitySnapshot().ActiveSessions == 1
                    && host.AdmissionSnapshot.ActiveSessions == 1,
                    "Cancelled observer cannot consume or dispose either active lease");
                catalogLease.Dispose();
                hostLease.Dispose();
                await MacroExtProviderShutdown.ShutdownAsync(registry, host)
                    .WaitAsync(TimeSpan.FromSeconds(4));
                Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown
                    && host.TryAcquireSession() == null,
                    "Completed follow-up certifies durable, terminal two-gate shutdown");
            }
            finally { catalogLease.Dispose(); hostLease.Dispose(); }
        });

        await check("MacroExt maintenance rejects a pre-cancelled observer without stranding host admission", async () =>
        {
            var host = new MacroExtEventHost();
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            await Cancelled(host.BeginAdmissionMaintenanceAsync(stop.Token));
            Require(!host.AdmissionSnapshot.IsInMaintenance && !host.AdmissionSnapshot.IsShutdown,
                "Pre-cancelled maintenance cannot capture an exclusive window");
            using var admitted = host.TryAcquireSession();
            Require(admitted != null, "Available host remains usable");
        });
    }
}
