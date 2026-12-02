using MiniMacro2.Core.Hosting;

/// <summary>Independent Core-only API and cancellation regression for host admissions.</summary>
internal static class CoreConsumerGateBoundaryChecks
{
    internal static async Task RunAsync()
    {
        var gate = new HostSessionAdmissionGate(maxConcurrentSessions: 1, maxPendingWaiters: 2);
        var original = gate.Snapshot();
        Require(original.SessionLimit == 1 && original.WaiterLimit == 2 &&
            !original.IsShutdown && !original.IsInMaintenance, "original Core snapshot");
        using (var pause = await gate.BeginMaintenanceAsync().WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Require(gate.Snapshot().IsInMaintenance && gate.TryAcquire() == null,
                "Core maintenance flag and no bypass");
            Require(await gate.AcquireAsync().WaitAsync(TimeSpan.FromSeconds(5)) == null,
                "Core asynchronous admission denied");
        }
        Require(!original.IsInMaintenance && !gate.Snapshot().IsInMaintenance,
            "Core snapshot isolation and release");

        using var active = gate.TryAcquire()
            ?? throw new InvalidOperationException("Core acquired lease after maintenance");
        using var cancelled = new CancellationTokenSource();
        var pending = gate.AcquireAsync(cancelled.Token);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (gate.Snapshot().PendingWaiters != 1 && DateTime.UtcNow < until)
            await Task.Delay(5);
        Require(gate.Snapshot().PendingWaiters == 1, "Core pending waiter observable");
        cancelled.Cancel();
        try
        {
            using var failed = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("cancelled Core waiter was granted");
        }
        catch (OperationCanceledException) { }
        Require(gate.Snapshot().PendingWaiters == 0 && gate.Snapshot().ActiveSessions == 1,
            "Core cancellation does not dispose another lease");
        active.Dispose();
        await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Require(gate.Snapshot().IsShutdown && !gate.Snapshot().IsInMaintenance &&
            gate.Snapshot().ActiveSessions == 0 && gate.TryAcquire() == null,
            "Core terminal host state is irreversible");
        Console.WriteLine("CoreConsumer gate boundary PASS");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
