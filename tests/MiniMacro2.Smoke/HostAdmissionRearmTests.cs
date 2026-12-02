using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;

/// <summary>
/// FIFO host admission across a short maintenance window. A wake is not a lease:
/// after revalidation an unavailable slot requires a *new* wait signal.
/// </summary>
internal static class HostAdmissionRearmTests
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static async Task AwaitWaiters(HostSessionAdmissionGate host, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(4);
        while (host.Snapshot().PendingWaiters != count && DateTime.UtcNow < until)
            await Task.Delay(5);
        Require(host.Snapshot().PendingWaiters == count, "Expected FIFO wait count " + count);
    }

    private static async Task Cancelled(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Cancelled gate operation unexpectedly succeeded");
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host FIFO releases only a real lease after aborted maintenance", async () =>
        {
            var host = new HostSessionAdmissionGate(1, 2);
            using var held = host.TryAcquire();
            Require(held != null, "Primary physical lease acquired");
            using var stop = new CancellationTokenSource();
            var pending = host.AcquireAsync();
            await AwaitWaiters(host, 1);
            var update = host.BeginMaintenanceAsync(stop.Token);
            Require(host.Snapshot().IsInMaintenance && !update.IsCompleted,
                "Maintenance waits for held lease");
            stop.Cancel();
            await Cancelled(update);
            Require(!host.Snapshot().IsInMaintenance && host.Snapshot().ActiveSessions == 1,
                "Aborted maintenance cannot release active session");
            // Woken waiter may have observed the maintenance rejection, or may
            // have resumed just after the temporary window closed. Either is
            // legal; completing with a lease before release is not.
            if (pending.IsCompleted)
                Require(await pending.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                    "Maintenance may reject queued waiter but not grant occupied slot");
            held!.Dispose();
            using var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result == null || host.Snapshot().ActiveSessions == 1,
                "Retry either observes maintenance refusal or acquires released slot");
            Require(host.Snapshot().PendingWaiters == 0, "FIFO wait node eventually removed");
            using var again = host.TryAcquire();
            if (result == null)
                Require(again != null, "Rejected admission leaves host reusable");
            else Require(again == null, "Granted admission still owns exclusive physical slot");
        });

        await check("Host FIFO canceled waiter cannot strand a successor after maintenance wake", async () =>
        {
            var host = new HostSessionAdmissionGate(1, 2);
            var occupied = host.TryAcquire();
            Require(occupied != null, "Initial slot occupied");
            using var stopHead = new CancellationTokenSource();
            try
            {
                var first = host.AcquireAsync(stopHead.Token);
                await AwaitWaiters(host, 1);
                var second = host.AcquireAsync();
                await AwaitWaiters(host, 2);
                using var stopMaintenance = new CancellationTokenSource();
                var update = host.BeginMaintenanceAsync(stopMaintenance.Token);
                stopMaintenance.Cancel();
                await Cancelled(update);
                stopHead.Cancel();
                try
                {
                    var maybeLease = await first.WaitAsync(TimeSpan.FromSeconds(4));
                    Require(maybeLease == null, "Maintenance refusal cannot grant cancelled head");
                }
                catch (OperationCanceledException) { }
                occupied!.Dispose();
                using var next = await second.WaitAsync(TimeSpan.FromSeconds(4));
                Require(next == null || host.Snapshot().ActiveSessions == 1,
                    "Surviving successor cannot bypass exclusive physical admission");
                Require(host.Snapshot().PendingWaiters == 0,
                    "FIFO cancellation and maintenance reclaim both wait nodes");
                if (next == null)
                {
                    using var reopened = host.TryAcquire();
                    Require(reopened != null, "Host reusable after both waiters refused");
                }
            }
            finally { occupied!.Dispose(); }
        });

        await check("MacroExt async physical lease survives aborted admission maintenance", async () =>
        {
            var host = new MacroExtEventHost(2);
            var occupied = host.TryAcquireSession();
            Require(occupied != null, "MacroExt exclusive lease acquired");
            try
            {
                var pending = host.AcquireSessionAsync(CancellationToken.None);
                var until = DateTime.UtcNow.AddSeconds(4);
                while (host.AdmissionSnapshot.PendingWaiters != 1 && DateTime.UtcNow < until)
                    await Task.Delay(5);
                Require(host.AdmissionSnapshot.PendingWaiters == 1, "Physical host waiter queued");
                using var stop = new CancellationTokenSource();
                var update = host.BeginAdmissionMaintenanceAsync(stop.Token);
                stop.Cancel();
                await Cancelled(update);
                Require(!host.AdmissionSnapshot.IsInMaintenance
                    && host.AdmissionSnapshot.ActiveSessions == 1,
                    "Maintenance cancellation cannot dispose the existing physical lease");
                occupied!.Dispose();
                using var acquired = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                Require(acquired == null || host.AdmissionSnapshot.ActiveSessions == 1,
                    "MacroExt host either refuses old waiter or grants after actual release");
                Require(host.AdmissionSnapshot.PendingWaiters == 0,
                    "No stale host waiter survives aborted maintenance");
            }
            finally { occupied!.Dispose(); }
        });

        await check("Host rearmed FIFO wait cannot affect admission on a separate host", async () =>
        {
            var first = new HostSessionAdmissionGate(1);
            var second = new HostSessionAdmissionGate(1);
            using var firstHeld = first.TryAcquire();
            var blocked = first.AcquireAsync();
            await AwaitWaiters(first, 1);
            using var stopped = new CancellationTokenSource();
            var maintenance = first.BeginMaintenanceAsync(stopped.Token);
            stopped.Cancel();
            await Cancelled(maintenance);
            using var other = second.TryAcquire();
            Require(other != null && second.Snapshot().ActiveSessions == 1 &&
                !second.Snapshot().IsInMaintenance && !second.Snapshot().IsShutdown,
                "Unrelated host retains independent admission and maintenance state");
            firstHeld!.Dispose();
            using var maybe = await blocked.WaitAsync(TimeSpan.FromSeconds(4));
            Require(first.Snapshot().PendingWaiters == 0,
                "First host eventually drains its own admission waiter");
        });
    }
}
