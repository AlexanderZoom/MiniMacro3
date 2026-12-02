using MiniMacro2.Core.Hosting;

/// <summary>Snapshot ABI, FIFO cancellation and terminal host lifecycle regressions.</summary>
internal static class HostGateBoundaryRegressionTests
{
    private static void Require(bool value, string details)
    {
        if (!value) throw new InvalidOperationException(details);
    }

    private static async Task AwaitPending(HostSessionAdmissionGate gate, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (gate.Snapshot().PendingWaiters != expected && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Require(gate.Snapshot().PendingWaiters == expected, "FIFO pending count");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host snapshot exposes real maintenance state transitions", async () =>
        {
            var gate = new HostSessionAdmissionGate(2, 3);
            var initial = gate.Snapshot();
            Require(!initial.IsInMaintenance && !initial.IsShutdown && initial.SessionLimit == 2
                && initial.WaiterLimit == 3, "initial immutable snapshot");
            using (var pause = await gate.BeginMaintenanceAsync().WaitAsync(TimeSpan.FromSeconds(4)))
            {
                var suspended = gate.Snapshot();
                Require(suspended.IsInMaintenance && !suspended.IsShutdown, "exclusive snapshot");
                Require(!initial.IsInMaintenance, "previous snapshots must not change retroactively");
            }
            Require(!gate.Snapshot().IsInMaintenance, "maintenance released");
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.Snapshot().IsShutdown && !gate.Snapshot().IsInMaintenance,
                "terminal snapshot supersedes maintenance");
        });

        await check("Host FIFO oldest cancellation forwards slot to next waiter", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 3);
            using var owner = gate.TryAcquire()
                ?? throw new InvalidOperationException("first physical lease");
            using var stop = new CancellationTokenSource();
            var first = gate.AcquireAsync(stop.Token);
            var second = gate.AcquireAsync();
            await AwaitPending(gate, 2);
            stop.Cancel();
            try
            {
                using var invalid = await first.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled head was admitted");
            }
            catch (OperationCanceledException) { }
            await AwaitPending(gate, 1);
            Require(!second.IsCompleted && gate.Snapshot().ActiveSessions == 1,
                "successor waits while physical slot busy");
            owner.Dispose();
            using (var next = await second.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(next != null && gate.Snapshot().ActiveSessions == 1,
                    "successor receives exactly one physical lease");
            Require(gate.Snapshot().ActiveSessions == 0 && gate.Snapshot().PendingWaiters == 0,
                "no leaked slot or waiting node");
        });

        await check("Host FIFO maximum pending queue refuses overflow without stealing a slot", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 1);
            using var current = gate.TryAcquire()
                ?? throw new InvalidOperationException("active physical lease");
            var queued = gate.AcquireAsync();
            await AwaitPending(gate, 1);
            var refused = await gate.AcquireAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Require(refused == null && gate.Snapshot().Refusals == 1
                && gate.Snapshot().PendingWaiters == 1,
                "bounded queue overflow cannot bypass first waiter");
            current.Dispose();
            using (var admitted = await queued.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(admitted != null, "oldest pending node eventually admitted");
            Require(gate.Snapshot().ActiveSessions == 0, "overflow must not leak a session");
        });

        await check("Host cancelling a non-head FIFO node cannot revoke oldest lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 3);
            using var current = gate.TryAcquire()
                ?? throw new InvalidOperationException("initial lease");
            var first = gate.AcquireAsync();
            using var stop = new CancellationTokenSource();
            var second = gate.AcquireAsync(stop.Token);
            await AwaitPending(gate, 2);
            stop.Cancel();
            try
            {
                using var invalid = await second.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancellation failed");
            }
            catch (OperationCanceledException) { }
            Require(gate.Snapshot().PendingWaiters == 1, "only cancelled node was removed");
            current.Dispose();
            using var admitted = await first.WaitAsync(TimeSpan.FromSeconds(4));
            Require(admitted != null, "oldest unaffected waiter admitted");
        });

        await check("Host waiting cancellation remains isolated from other physical hosts", async () =>
        {
            var busy = new HostSessionAdmissionGate(1);
            var other = new HostSessionAdmissionGate(1);
            using var active = busy.TryAcquire();
            Require(active != null, "busy lease");
            using var stop = new CancellationTokenSource();
            var waiting = busy.AcquireAsync(stop.Token);
            await AwaitPending(busy, 1);
            stop.Cancel();
            try
            {
                using var invalid = await waiting.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled waiter acquired");
            }
            catch (OperationCanceledException) { }
            using var independent = await other.AcquireAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Require(independent != null && other.Snapshot().ActiveSessions == 1
                && busy.Snapshot().PendingWaiters == 0,
                "unrelated gate remains independently executable");
        });

        await check("Host maintenance cancellation does not release live owner lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var active = gate.TryAcquire()
                ?? throw new InvalidOperationException("active lease");
            using var stop = new CancellationTokenSource();
            var pause = gate.BeginMaintenanceAsync(stop.Token);
            Require(gate.Snapshot().IsInMaintenance && !pause.IsCompleted,
                "maintenance waits until callback releases physical host");
            stop.Cancel();
            try
            {
                using var invalid = await pause.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled maintenance acquired");
            }
            catch (OperationCanceledException) { }
            Require(!gate.Snapshot().IsInMaintenance && gate.Snapshot().ActiveSessions == 1
                && gate.TryAcquire() == null, "cancellation never disposes another owner's lease");
            active.Dispose();
            using var granted = gate.TryAcquire();
            Require(granted != null, "gate usable after physical owner releases");
        });

        await check("Host repeated cancel and slot release never loses FIFO accounting", async () =>
        {
            for (int round = 0; round < 48; round++)
            {
                var gate = new HostSessionAdmissionGate(1, 2);
                using var lease = gate.TryAcquire()
                    ?? throw new InvalidOperationException("active lease");
                using var stop = new CancellationTokenSource();
                var canceled = gate.AcquireAsync(stop.Token);
                var successor = gate.AcquireAsync();
                await AwaitPending(gate, 2);
                var cancel = Task.Run(stop.Cancel);
                var release = Task.Run(lease.Dispose);
                await Task.WhenAll(cancel, release).WaitAsync(TimeSpan.FromSeconds(4));
                IDisposable? accidentallyAdmitted = null;
                try { accidentallyAdmitted = await canceled.WaitAsync(TimeSpan.FromSeconds(4)); }
                catch (OperationCanceledException) { }
                accidentallyAdmitted?.Dispose();
                using var final = await successor.WaitAsync(TimeSpan.FromSeconds(4))
                    ?? throw new InvalidOperationException("surviving FIFO waiter not admitted");
                final.Dispose();
                Require(gate.Snapshot().ActiveSessions == 0 && gate.Snapshot().PendingWaiters == 0,
                    "cancellation races leave no active or queued state");
            }
        });

        await check("Host gate invalid constructor bounds fail without allocation", () =>
        {
            foreach (int invalid in new[] { -1, 0, HostSessionAdmissionGate.MaximumConcurrentSessions + 1 })
            {
                try { _ = new HostSessionAdmissionGate(invalid); throw new Exception("invalid capacity accepted"); }
                catch (ArgumentOutOfRangeException) { }
            }
            foreach (int invalid in new[] { -1, 0, HostSessionAdmissionGate.MaximumPendingWaiters + 1 })
            {
                try { _ = new HostSessionAdmissionGate(1, invalid); throw new Exception("invalid queue accepted"); }
                catch (ArgumentOutOfRangeException) { }
            }
            return Task.CompletedTask;
        });
    }
}
