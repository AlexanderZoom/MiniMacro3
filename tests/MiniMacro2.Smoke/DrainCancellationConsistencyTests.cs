using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// Cross-boundary cancellation rules for registry and physical host draining.
/// Tests use no Windows UI or real input and never assert PASS for unrun tests.
/// </summary>
internal static class DrainCancellationConsistencyTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task MustCancel(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Cancelled drain incorrectly reported success");
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Pre-cancelled idle registry shutdown is terminal but cancels observer", async () =>
        {
            var registry = new CommandRegistry();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(registry.ShutdownAsync(cancellation.Token));
            Require(registry.ActivitySnapshot().IsShutdown, "permanent close retained");
            await registry.ShutdownAsync();
            Require(registry.ActivitySnapshot().ActiveSessions == 0, "drain completes");
        });

        await check("Pre-cancelled idle host shutdown is terminal but cancels observer", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(gate.ShutdownAsync(cancellation.Token));
            Require(gate.Snapshot().IsShutdown && gate.TryAcquire() == null,
                "permanent host shutdown retained");
            await gate.ShutdownAsync();
        });

        await check("Repeated drained registry shutdown observes newly cancelled caller", async () =>
        {
            var registry = new CommandRegistry();
            await registry.ShutdownAsync();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(registry.ShutdownAsync(cancellation.Token));
            Require(registry.ActivitySnapshot().IsShutdown, "no reopen on cancellation");
        });

        await check("Repeated drained host shutdown observes newly cancelled caller", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            await gate.ShutdownAsync();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(gate.ShutdownAsync(cancellation.Token));
            Require(gate.Snapshot().IsShutdown, "no reopen on cancellation");
        });

        await check("Pre-cancelled registry maintenance never starts an exclusive lease", async () =>
        {
            var registry = new CommandRegistry();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(registry.BeginMaintenanceAsync(cancellation.Token));
            Require(!registry.ActivitySnapshot().MaintenanceActive, "no half-open maintenance");
            using var normal = registry.Acquire(registry.Snapshot());
            Require(registry.ActivitySnapshot().ActiveSessions == 1, "still admits normal sessions");
        });

        await check("Pre-cancelled host maintenance leaves admission open", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(gate.BeginMaintenanceAsync(cancellation.Token));
            Require(!gate.Snapshot().IsInMaintenance, "no half-open host maintenance");
            using var normal = gate.TryAcquire();
            Require(normal != null, "host still open");
        });

        await check("Cancelled registry maintenance reopens only after exclusive lease unwinds", async () =>
        {
            var registry = new CommandRegistry(1);
            using var owner = registry.Acquire(registry.Snapshot());
            using var cancellation = new CancellationTokenSource();
            var pending = registry.BeginMaintenanceAsync(cancellation.Token);
            Require(registry.ActivitySnapshot().MaintenanceActive, "admission suspended");
            cancellation.Cancel();
            await MustCancel(pending);
            Require(!registry.ActivitySnapshot().MaintenanceActive, "maintenance removed after cancellation");
            owner.Dispose();
            using var admitted = registry.Acquire(registry.Snapshot());
            Require(registry.ActivitySnapshot().ActiveSessions == 1, "capacity restored");
        });

        await check("Cancelled host maintenance reopens only after owner unwinds", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var owner = gate.TryAcquire();
            Require(owner != null, "owner acquired");
            using var cancellation = new CancellationTokenSource();
            var pending = gate.BeginMaintenanceAsync(cancellation.Token);
            Require(gate.Snapshot().IsInMaintenance, "admission suspended");
            cancellation.Cancel();
            await MustCancel(pending);
            Require(!gate.Snapshot().IsInMaintenance, "maintenance released");
            owner!.Dispose();
            using var admitted = gate.TryAcquire();
            Require(admitted != null, "host admission restored");
        });

        await check("Cancelled registry drain never disposes a live lease", async () =>
        {
            var registry = new CommandRegistry(1);
            using var active = registry.Acquire(registry.Snapshot());
            using var cancellation = new CancellationTokenSource();
            var waiting = registry.ShutdownAsync(cancellation.Token);
            cancellation.Cancel();
            await MustCancel(waiting);
            Require(registry.ActivitySnapshot().ActiveSessions == 1
                && registry.ActivitySnapshot().IsShutdown, "observer-only cancellation");
            active.Dispose();
            await registry.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Cancelled host drain never disposes a live lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var active = gate.TryAcquire();
            Require(active != null, "host lease acquired");
            using var cancellation = new CancellationTokenSource();
            var waiting = gate.ShutdownAsync(cancellation.Token);
            cancellation.Cancel();
            await MustCancel(waiting);
            Require(gate.Snapshot().ActiveSessions == 1 && gate.Snapshot().IsShutdown,
                "host observer-only cancellation");
            active!.Dispose();
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Pre-cancelled cooperative shutdown still closes registry", async () =>
        {
            var registry = new CommandRegistry();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await MustCancel(registry.ShutdownAndCancelAsync(cancelled.Token));
            Require(registry.ActivitySnapshot().IsShutdown, "cooperative close cannot reopen");
            await registry.ShutdownAsync();
        });

        await check("Pre-cancelled cancel-maintenance never reserves registry", async () =>
        {
            var registry = new CommandRegistry();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await MustCancel(registry.BeginMaintenanceAndCancelAsync(cancelled.Token));
            Require(!registry.ActivitySnapshot().MaintenanceActive, "no retained maintenance");
            using var next = registry.Acquire(registry.Snapshot());
            Require(registry.ActivitySnapshot().ActiveSessions == 1, "normal admission restored");
        });

        await check("Independent registry observer survives another cancelled shutdown wait", async () =>
        {
            var registry = new CommandRegistry(1);
            using var held = registry.Acquire(registry.Snapshot());
            using var cancelled = new CancellationTokenSource();
            var stoppedObserver = registry.ShutdownAsync(cancelled.Token);
            var healthyObserver = registry.ShutdownAsync();
            cancelled.Cancel();
            await MustCancel(stoppedObserver);
            Require(!healthyObserver.IsCompleted, "healthy observer still waits for active lease");
            held.Dispose();
            await healthyObserver.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().IsShutdown, "cancelled observer did not reopen");
        });

        await check("Independent physical host observer survives cancelled shutdown wait", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var held = gate.TryAcquire();
            Require(held != null, "host lease acquired");
            using var cancelled = new CancellationTokenSource();
            var stoppedObserver = gate.ShutdownAsync(cancelled.Token);
            var healthyObserver = gate.ShutdownAsync();
            cancelled.Cancel();
            await MustCancel(stoppedObserver);
            Require(!healthyObserver.IsCompleted, "healthy host observer still drains");
            held!.Dispose();
            await healthyObserver.WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.Snapshot().IsShutdown, "physical host remains terminated");
        });

        await check("Registry shutdown cancellation prevents later mock-host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"must-not-run\"\n", registry);
            Require(compiled.Success && compiled.Program != null, "compiled Core-only script");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await MustCancel(registry.ShutdownAsync(cancellation.Token));
            var host = new RecordingHost();
            var outcome = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(outcome.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN" && host.Trace.Count == 0,
                "no host callback after terminal cancellation");
        });
    }
}
