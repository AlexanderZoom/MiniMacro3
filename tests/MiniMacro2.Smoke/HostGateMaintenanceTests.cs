using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Reversible host-wide pause and quiescence, including real macro execution.</summary>
internal static class HostGateMaintenanceTests
{
    private static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    private static async Task AwaitWaiters(HostSessionAdmissionGate gate, int count)
    {
        var end = DateTime.UtcNow.AddSeconds(4);
        while (gate.Snapshot().PendingWaiters != count && DateTime.UtcNow < end)
            await Task.Delay(5);
        Require(gate.Snapshot().PendingWaiters == count, "waiter count " + count);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host maintenance on an idle gate pauses until disposal and then reopens", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using (var pause = await gate.BeginMaintenanceAsync().WaitAsync(TimeSpan.FromSeconds(4)))
            {
                Require(gate.Snapshot().IsInMaintenance && !gate.Snapshot().IsShutdown,
                    "host is temporarily paused");
                Require(gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                    "no synchronous or asynchronous bypass during exclusive maintenance");
            }
            Require(!gate.Snapshot().IsInMaintenance, "maintenance finished");
            using var active = await gate.AcquireAsync();
            Require(active != null, "gate grants a new lease after resume");
        });

        await check("Host maintenance snapshot reports exact paused and terminal states", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 2);
            var initial = gate.Snapshot();
            Require(initial.ActiveSessions == 0 && initial.PendingWaiters == 0
                && !initial.IsInMaintenance && !initial.IsShutdown && initial.Refusals == 0,
                "initial host snapshot");
            using (var lease = gate.TryAcquire())
            {
                Require(lease != null, "first physical lease");
                var queued = gate.AcquireAsync();
                await AwaitWaiters(gate, 1);
                var draining = gate.BeginMaintenanceAsync();
                var paused = gate.Snapshot();
                Require(paused.ActiveSessions == 1 && paused.PendingWaiters <= 1
                    && paused.IsInMaintenance && !paused.IsShutdown,
                    "maintenance state visible before physical drain");
                Require(await queued.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                    "pre-existing waiter denied without host effect");
                Require(!draining.IsCompleted, "live lease still blocks exclusive window");
                lease!.Dispose();
                using (var maintenance = await draining.WaitAsync(TimeSpan.FromSeconds(4)))
                {
                    var exclusive = gate.Snapshot();
                    Require(exclusive.ActiveSessions == 0 && exclusive.PendingWaiters == 0
                        && exclusive.IsInMaintenance && !exclusive.IsShutdown,
                        "exclusive window observes complete drain");
                }
            }
            var resumed = gate.Snapshot();
            Require(!resumed.IsInMaintenance && !resumed.IsShutdown
                && resumed.ActiveSessions == 0 && resumed.PendingWaiters == 0,
                "resumed host state");
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
            var terminal = gate.Snapshot();
            Require(terminal.IsShutdown && !terminal.IsInMaintenance
                && terminal.ActiveSessions == 0 && terminal.PendingWaiters == 0,
                "terminal host snapshot");
        });

        await check("Host maintenance wait cancellation cannot strand queued physical callers", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 2);
            using var held = gate.TryAcquire();
            Require(held != null, "host slot held");
            using var stop = new CancellationTokenSource();
            var first = gate.AcquireAsync(stop.Token);
            await AwaitWaiters(gate, 1);
            var second = gate.AcquireAsync();
            await AwaitWaiters(gate, 2);
            var maintenance = gate.BeginMaintenanceAsync();
            stop.Cancel();
            try { await first.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (OperationCanceledException) { }
            Require(await second.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                "other waiter rejected while maintenance pending");
            held!.Dispose();
            using (var exclusive = await maintenance.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(gate.Snapshot().PendingWaiters == 0 && gate.Snapshot().ActiveSessions == 0,
                    "cancellation and refusal fully drained");
            using var fresh = await gate.AcquireAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Require(fresh != null, "fresh caller admitted after canceled queue drained");
        });

        await check("Maintenance rejects prior FIFO waiters and drains all live leases", async () =>
        {
            var gate = new HostSessionAdmissionGate(2, 3);
            var a = gate.TryAcquire();
            var b = gate.TryAcquire();
            Require(a != null && b != null, "both sessions acquired");
            var queued = new[] { gate.AcquireAsync(), gate.AcquireAsync(), gate.AcquireAsync() };
            await AwaitWaiters(gate, 3);
            var pauseTask = gate.BeginMaintenanceAsync();
            Require(!pauseTask.IsCompleted, "active physical leases prevent maintenance completion");
            var denied = await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(4));
            Require(denied.All(x => x == null) && gate.Snapshot().PendingWaiters == 0,
                "all queued callers were refused and freed");
            Require(gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "all admission barred while draining");
            a!.Dispose();
            Require(!pauseTask.IsCompleted, "second active lease remains");
            b!.Dispose();
            using (var pause = await pauseTask.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(gate.Snapshot().ActiveSessions == 0, "exclusive window begins only after drain");
            using var resumed = gate.TryAcquire();
            Require(resumed != null, "capacity recovered");
        });

        await check("Double-disposing host maintenance lease never closes a resumed gate", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            var pause = await gate.BeginMaintenanceAsync();
            pause.Dispose();
            pause.Dispose();
            using var again = gate.TryAcquire();
            Require(again != null && !gate.Snapshot().IsInMaintenance,
                "double dispose does not reenter maintenance");
        });

        await check("Parallel maintenance requests cannot share an exclusive host window", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var pause = await gate.BeginMaintenanceAsync();
            try
            {
                using var invalid = await gate.BeginMaintenanceAsync();
                throw new Exception("overlapping host maintenance was accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already active")) { }
            Require(gate.Snapshot().IsInMaintenance, "first lease remains owner");
        });

        await check("Cancelling a pending host maintenance window safely resumes admission", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var active = gate.TryAcquire();
            using var stop = new CancellationTokenSource();
            var pending = gate.BeginMaintenanceAsync(stop.Token);
            Require(!pending.IsCompleted && gate.Snapshot().IsInMaintenance,
                "maintenance must wait for active callback");
            stop.Cancel();
            try
            {
                using var invalid = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled maintenance was granted");
            }
            catch (OperationCanceledException) { }
            Require(!gate.Snapshot().IsInMaintenance && !gate.Snapshot().IsShutdown,
                "cancelled maintenance cannot hold gate hostage");
            active!.Dispose();
            using var recovered = gate.TryAcquire();
            Require(recovered != null, "admission remains possible after cancelled attempt");
        });

        await check("Already cancelled maintenance cannot close or disturb a host gate", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            try
            {
                using var invalid = await gate.BeginMaintenanceAsync(stop.Token);
                throw new Exception("already cancelled maintenance succeeded");
            }
            catch (OperationCanceledException) { }
            Require(!gate.Snapshot().IsInMaintenance && !gate.Snapshot().IsShutdown,
                "cancelled request never modified host state");
            using var admitted = gate.TryAcquire();
            Require(admitted != null, "host remains open");
        });

        await check("Shutdown during host maintenance is terminal even after lease disposal", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var pause = await gate.BeginMaintenanceAsync();
            var closing = gate.ShutdownAsync();
            Require(!closing.IsCompleted && gate.Snapshot().IsInMaintenance,
                "live maintenance lease delays final shutdown");
            pause.Dispose();
            await closing.WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.Snapshot().IsShutdown && !gate.Snapshot().IsInMaintenance &&
                gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "maintenance lease cannot reopen terminal host gate");
            try
            {
                using var invalid = await gate.BeginMaintenanceAsync();
                throw new Exception("maintenance accepted after shutdown");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("shut down")) { }
        });

        await check("Shutdown supersedes pending maintenance without granting exclusive lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            var active = gate.TryAcquire();
            Require(active != null, "active slot");
            var waiting = gate.BeginMaintenanceAsync();
            var closing = gate.ShutdownAsync();
            active!.Dispose();
            await closing.WaitAsync(TimeSpan.FromSeconds(4));
            try
            {
                using var invalid = await waiting.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("shutdown granted obsolete maintenance");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("superseded")) { }
            Require(gate.Snapshot().IsShutdown && !gate.Snapshot().IsInMaintenance,
                "terminal state persists without maintenance lease");
        });

        await check("Host shutdown cancellation cannot bypass an exclusive maintenance lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var lease = await gate.BeginMaintenanceAsync();
            using var token = new CancellationTokenSource();
            var first = gate.ShutdownAsync(token.Token);
            token.Cancel();
            try
            {
                await first.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled shutdown waiter succeeded");
            }
            catch (OperationCanceledException) { }
            var second = gate.ShutdownAsync();
            Require(!second.IsCompleted && gate.Snapshot().IsShutdown && gate.Snapshot().IsInMaintenance,
                "shutdown observer does not bypass maintenance lifetime");
            lease.Dispose();
            await second.WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.TryAcquire() == null, "no admission after last lease");
        });

        await check("Physical host waits for maintenance without any active macro", async () =>
        {
            var host = new MacroExtEventHost();
            var pause = await host.BeginAdmissionMaintenanceAsync();
            var shutting = host.ShutdownAsync();
            Require(!shutting.IsCompleted && host.AdmissionSnapshot.IsInMaintenance,
                "empty but maintained host is not safe to unload");
            pause.Dispose();
            await shutting.WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsShutdown && host.TryAcquireSession() == null,
                "shutdown remains terminal after maintenance release");
        });

        await check("Maintenance of one host cannot affect a different host", async () =>
        {
            var first = new HostSessionAdmissionGate(1);
            var second = new HostSessionAdmissionGate(1);
            using var exclusive = await first.BeginMaintenanceAsync();
            using var unaffected = await second.AcquireAsync();
            Require(unaffected != null && first.TryAcquire() == null,
                "independent physical hosts have independent pauses");
        });

        await check("Host maintenance cancellation and shutdown race keeps physical leases safe", async () =>
        {
            for (int repeat = 0; repeat < 32; repeat++)
            {
                var gate = new HostSessionAdmissionGate(1, 2);
                var active = gate.TryAcquire();
                Require(active != null, "initial lease");
                using var stop = new CancellationTokenSource();
                var pending = gate.AcquireAsync(stop.Token);
                await AwaitWaiters(gate, 1);
                var maintenance = gate.BeginMaintenanceAsync();
                var shutdown = Task.Run(() => gate.ShutdownAsync());
                var cancel = Task.Run(() => stop.Cancel());
                await cancel.WaitAsync(TimeSpan.FromSeconds(4));
                try
                {
                    Require(await pending.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                    "shutdown or maintenance rejects queued caller");
                }
                catch (OperationCanceledException) { }
                active!.Dispose();
                try
                {
                    using var noMaintenance = await maintenance.WaitAsync(TimeSpan.FromSeconds(4));
                    // The granted update lease is part of the shutdown drain.
                    // Release it before awaiting terminal completion.
                    Require(!shutdown.IsCompleted || !gate.Snapshot().IsInMaintenance,
                        "cannot certify shutdown while maintenance remains active");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("superseded")) { }
                await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
                Require(gate.Snapshot().IsShutdown && gate.Snapshot().ActiveSessions == 0
                    && gate.Snapshot().PendingWaiters == 0 && !gate.Snapshot().IsInMaintenance,
                    "concurrent stop drains the queue and keeps terminal admission closed");
            }
        });

        await check("Host maintenance drains live macro and rejects queue before resume E2E", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"host-maintenance\"\n", registry);
            Require(compiled.Success, "compile maintenance E2E script");
            var host = new AsyncGateHost();
            var running = new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var pending = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            await AwaitWaiters(host.Gate, 1);
            var maintenanceTask = host.Gate.BeginMaintenanceAsync();
            var denied = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(denied.ErrorCode == "MM2-E-HOST-BUSY" && host.LogCount == 1,
                "queued script rejected without running a callback");
            Require(!maintenanceTask.IsCompleted && host.Gate.Snapshot().IsInMaintenance,
                "maintenance respects running macro lease");
            host.ReleaseFirst();
            Require((await running.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "running callback completed its cleanup");
            using (var exclusive = await maintenanceTask.WaitAsync(TimeSpan.FromSeconds(4)))
            {
                var during = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
                Require(during.ErrorCode == "MM2-E-HOST-BUSY" && host.LogCount == 1,
                    "macro effects barred during maintenance window");
            }
            var after = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(after.Status == MacroRunStatus.Completed && host.LogCount == 2,
                "macro executes after exclusive host maintenance is disposed");
            Require(registry.ActivitySnapshot().ActiveSessions == 0 &&
                host.Gate.Snapshot().ActiveSessions == 0, "no retained host or registry resources");
        });
    }
}
