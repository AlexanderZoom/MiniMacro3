using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Host-owned irreversible shutdown and drain, including actual .mm2 execution.</summary>
internal static class HostAdmissionShutdownTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static async Task AwaitWaiters(HostSessionAdmissionGate gate, int count)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (gate.Snapshot().PendingWaiters != count && DateTime.UtcNow < until)
            await Task.Delay(5);
        Require(gate.Snapshot().PendingWaiters == count, "pending waiter count " + count);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Idle host shutdown is terminal and idempotent", async () =>
        {
            var gate = new HostSessionAdmissionGate(2);
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "closed gate never grants a lease");
            var state = gate.Snapshot();
            Require(state.IsShutdown && state.ActiveSessions == 0 && state.PendingWaiters == 0,
                "terminal empty state");
        });

        await check("Shutdown waits for every active lease, including double-dispose", async () =>
        {
            var gate = new HostSessionAdmissionGate(2);
            var first = gate.TryAcquire();
            var second = gate.TryAcquire();
            Require(first != null && second != null, "both slots acquired");
            var drain = gate.ShutdownAsync();
            Require(!drain.IsCompleted && gate.Snapshot().IsShutdown, "shutdown waits for live slots");
            first!.Dispose();
            first.Dispose();
            Require(!drain.IsCompleted && gate.Snapshot().ActiveSessions == 1,
                "one live slot remains after idempotent disposal");
            second!.Dispose();
            await drain.WaitAsync(TimeSpan.FromSeconds(4));
            Require(gate.Snapshot().ActiveSessions == 0, "all slots drained");
        });

        await check("Shutdown wakes every FIFO waiter and prevents new host admission", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 3);
            using var held = gate.TryAcquire();
            Require(held != null, "owner holds slot");
            var queued = Enumerable.Range(0, 3).Select(_ => gate.AcquireAsync()).ToArray();
            await AwaitWaiters(gate, 3);
            var drain = gate.ShutdownAsync();
            var rejected = await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(4));
            Require(rejected.All(x => x == null) && gate.Snapshot().PendingWaiters == 0,
                "all waiting callers rejected without leases");
            Require(!drain.IsCompleted && gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "shutdown still waits for owner, new callers cannot bypass");
            held!.Dispose();
            await drain.WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Cancelling shutdown wait cannot reopen host or dispose live lease", async () =>
        {
            var gate = new HostSessionAdmissionGate(1);
            using var owner = gate.TryAcquire();
            using var stop = new CancellationTokenSource();
            var interrupted = gate.ShutdownAsync(stop.Token);
            stop.Cancel();
            try { await interrupted.WaitAsync(TimeSpan.FromSeconds(4)); throw new Exception("wait did not cancel"); }
            catch (OperationCanceledException) { }
            Require(gate.Snapshot().IsShutdown && gate.Snapshot().ActiveSessions == 1,
                "cancel affects only shutdown observer");
            Require(gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "gate remains terminal after caller cancellation");
            owner!.Dispose();
            await gate.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Host cancellation and shutdown race always reclaim queue nodes", async () =>
        {
            for (int i = 0; i < 32; i++)
            {
                var gate = new HostSessionAdmissionGate(1, 2);
                using var owner = gate.TryAcquire();
                using var stop = new CancellationTokenSource();
                var pending = gate.AcquireAsync(stop.Token);
                await AwaitWaiters(gate, 1);
                var closing = Task.Run(() => gate.ShutdownAsync());
                var cancel = Task.Run(() => stop.Cancel());
                await cancel.WaitAsync(TimeSpan.FromSeconds(4));
                try
                {
                    Require(await pending.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                    "shutdown returns null without granting a lease");
                }
                catch (OperationCanceledException) { } // Cancellation may win the race.
                owner!.Dispose();
                await closing.WaitAsync(TimeSpan.FromSeconds(4));
                Require(gate.Snapshot().PendingWaiters == 0 && gate.Snapshot().ActiveSessions == 0,
                    "no retained node or lease after race");
            }
        });

        await check("Shutdown of one host never affects an independent host", async () =>
        {
            var closing = new HostSessionAdmissionGate(1);
            var independent = new HostSessionAdmissionGate(1);
            using var active = closing.TryAcquire();
            var drain = closing.ShutdownAsync();
            using (var unaffected = await independent.AcquireAsync())
                Require(unaffected != null && independent.Snapshot().ActiveSessions == 1,
                    "unrelated host admitted");
            active!.Dispose();
            await drain.WaitAsync(TimeSpan.FromSeconds(4));
            using var reopened = independent.TryAcquire();
            Require(!independent.Snapshot().IsShutdown && reopened != null,
                "unrelated host still open");
        });

        await check("Host shutdown drains real running macro and refuses queued macro effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"shutdown-private\"\n", registry);
            Require(compiled.Success, "compile E2E host shutdown script");
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queued = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true, CaptureTrace = true });
            await AwaitWaiters(host.Gate, 1);
            var drain = host.Gate.ShutdownAsync();
            var denied = await queued.WaitAsync(TimeSpan.FromSeconds(4));
            Require(denied.ErrorCode == "MM2-E-HOST-BUSY" && denied.Usage.HostOperations == 0
                && host.LogCount == 1 && !drain.IsCompleted,
                "closed host refuses queued script before effects, waits for live callback");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "running callback completes normally");
            await drain.WaitAsync(TimeSpan.FromSeconds(4));
            var later = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(later.ErrorCode == "MM2-E-HOST-BUSY" && host.LogCount == 1,
                "future scripts cannot execute on closed host");
            Require(registry.ActivitySnapshot().ActiveSessions == 0
                && !registry.ActivitySnapshot().UnsafeCleanup, "safe shutdown does not quarantine registry");
        });
    }
}
