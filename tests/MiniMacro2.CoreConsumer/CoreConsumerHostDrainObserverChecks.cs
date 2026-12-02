using System;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;

/// <summary>Independent Core-only consumer check of cancellable host drain observers.</summary>
internal static class CoreConsumerHostDrainObserverChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task RequireCancelled(Task pending)
    {
        try
        {
            await pending.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Cancelled host drain unexpectedly completed");
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task RunAsync()
    {
        var gate = new HostSessionAdmissionGate(1);
        var lease = gate.TryAcquire();
        Require(lease != null, "Independent consumer acquired physical lease");
        try
        {
            using var stop = new CancellationTokenSource();
            Task interrupted = gate.ShutdownAsync(stop.Token);
            Task durable = gate.ShutdownAsync();
            Require(gate.Snapshot().IsShutdown && !durable.IsCompleted,
                "Terminal host gate waits for physical lease");
            stop.Cancel();
            await RequireCancelled(interrupted);
            Require(!durable.IsCompleted && gate.TryAcquire() == null
                && gate.Snapshot().ActiveSessions == 1,
                "Observer cancellation does not release input or reopen physical admission");
            lease!.Dispose();
            await durable.WaitAsync(TimeSpan.FromSeconds(4));
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
            using var alreadyCancelled = new CancellationTokenSource();
            alreadyCancelled.Cancel();
            await RequireCancelled(gate.ShutdownAsync(alreadyCancelled.Token));
            Require(gate.Snapshot().IsShutdown && gate.TryAcquire() == null,
                "Post-drain observer cancellation still cannot reopen terminal host");
        }
        finally { lease!.Dispose(); }
        Console.WriteLine("CoreConsumer physical host drain observer PASS");
    }
}
