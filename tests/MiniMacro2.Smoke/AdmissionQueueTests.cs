using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Native regression matrix for opt-in bounded, cancellation-safe admission.</summary>
internal static class AdmissionQueueTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static CompiledProgram Compile(CommandRegistry registry, string source = "log \"accepted\"\n")
    {
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success, "compile " + string.Join(";", compilation.Diagnostics));
        return compilation.Program!;
    }

    private static async Task WaitForQueuedAsync(CommandRegistry registry, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(4);
        while (registry.ActivitySnapshot().PendingAdmissionWaiters != count)
        {
            if (DateTime.UtcNow > until) throw new InvalidOperationException("admission waiter count timeout");
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Optional admission waits until an existing run releases its slot", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var program = Compile(registry);
            var host = new RecordingHost();
            var options = new MacroExecutionOptions { WaitForCapacity = true, CaptureTrace = true };
            var borrowed = registry.Acquire(registry.Snapshot());
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host, options);
            try
            {
                await WaitForQueuedAsync(registry, 1);
                Require(!pending.IsCompleted && host.Trace.Count == 0 && host.WaitCount == 0,
                    "no early host operation");
                var snapshot = registry.ActivitySnapshot();
                Require(snapshot.AdmissionWaiterLimit == 2 && snapshot.CapacityRefusals == 0
                    && snapshot.AdmissionWaitRefusals == 0 && snapshot.ActiveSessions == 1,
                    "pending admission is not a capacity refusal");
            }
            finally { borrowed.Dispose(); }
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:accepted" }),
                "host starts once after free slot");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0
                && registry.ActivitySnapshot().ActiveSessions == 0, "admission cleanup");
        });

        await check("Waiting admission can be cancelled without touching host", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            var host = new RecordingHost();
            using var blocked = registry.Acquire(registry.Snapshot());
            using var stop = new CancellationTokenSource();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true }, stop.Token);
            await WaitForQueuedAsync(registry, 1);
            stop.Cancel();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED",
                "owner cancellation is not a capacity fault");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0
                && registry.ActivitySnapshot().CapacityRefusals == 0 && host.Trace.Count == 0,
                "no abandoned queue registration");
        });

        await check("Waiting admission consumes the real execution time budget", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            var host = new RecordingHost();
            using var blocked = registry.Acquire(registry.Snapshot());
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForCapacity = true,
                    MaxDuration = TimeSpan.FromMilliseconds(100)
                }).WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-TIME-BUDGET", "deadline applied before host access");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0 && host.Trace.Count == 0,
                "deadline returns pending allocation");
        });

        await check("Precancelled opt-in run never enters the waiting queue", async () =>
        {
            var registry = new CommandRegistry(1, 1);
            var program = Compile(registry);
            using var borrowed = registry.Acquire(registry.Snapshot());
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true }, stop.Token);
            Require(result.Status == MacroRunStatus.Cancelled
                && registry.ActivitySnapshot().PendingAdmissionWaiters == 0
                && registry.ActivitySnapshot().AdmissionWaitRefusals == 0
                && host.Trace.Count == 0, "cancel before queuing");
        });

        await check("Legacy immediate admission remains a distinct policy", async () =>
        {
            var registry = new CommandRegistry(1, 1);
            var program = Compile(registry);
            using var borrowed = registry.Acquire(registry.Snapshot());
            using var stop = new CancellationTokenSource();
            var waiting = new MacroRuntime().RunWithOptionsAsync(program, registry,
                new RecordingHost(), new MacroExecutionOptions { WaitForCapacity = true }, stop.Token);
            await WaitForQueuedAsync(registry, 1);
            var fast = await new MacroRuntime().RunWithOptionsAsync(program, registry,
                new RecordingHost(), new MacroExecutionOptions());
            Require(fast.ErrorCode == "MM2-E-SESSION-LIMIT"
                && registry.ActivitySnapshot().CapacityRefusals == 1
                && registry.ActivitySnapshot().AdmissionWaitRefusals == 0,
                "old default does not join or disturb the waiting queue");
            stop.Cancel();
            Require((await waiting.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "queue cleanup after mixed policies");
        });

        await check("Admission wait queue has a configurable hard limit", async () =>
        {
            var registry = new CommandRegistry(1, 1);
            var program = Compile(registry);
            using var blocked = registry.Acquire(registry.Snapshot());
            using var stop = new CancellationTokenSource();
            var waiting = new MacroRuntime().RunWithOptionsAsync(program, registry, new RecordingHost(),
                new MacroExecutionOptions { WaitForCapacity = true }, stop.Token);
            await WaitForQueuedAsync(registry, 1);
            var deniedHost = new RecordingHost();
            var denied = await new MacroRuntime().RunWithOptionsAsync(program, registry, deniedHost,
                new MacroExecutionOptions { WaitForCapacity = true });
            Require(denied.Status == MacroRunStatus.Faulted
                && denied.ErrorCode == "MM2-E-SESSION-QUEUE-LIMIT", "distinct bounded queue fault");
            Require(registry.ActivitySnapshot().AdmissionWaitRefusals == 1
                && registry.ActivitySnapshot().CapacityRefusals == 0
                && deniedHost.Trace.Count == 0, "separate rejection accounting");
            stop.Cancel();
            Require((await waiting.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "first waiter remains cancelable");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0, "queue returns slot");
        });

        await check("Invalid waiter limit rejected before registering callbacks", () =>
        {
            foreach (int limit in new[] { 0, -1, 4097, int.MaxValue })
            {
                try { _ = new CommandRegistry(1, limit); throw new Exception("accepted invalid limit"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxAdmissionWaiters") { }
            }
            Require(new CommandRegistry().AdmissionWaiterLimit == CommandRegistry.DefaultAdmissionWaiterLimit,
                "default ABI constructor preserved");
            return Task.CompletedTask;
        });

        await check("Maintenance preempts pending capacity admission", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            var borrowed = registry.Acquire(registry.Snapshot());
            var host = new RecordingHost();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true });
            await WaitForQueuedAsync(registry, 1);
            var maintenance = registry.BeginMaintenanceAsync();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-CATALOG-MAINTENANCE" && host.Trace.Count == 0,
                "maintenance gates waiting host");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0
                && registry.ActivitySnapshot().MaintenanceActive, "no lost admission registrations");
            borrowed.Dispose();
            using (var permit = await maintenance.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(registry.ActivitySnapshot().ActiveSessions == 0, "drained before permit");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "maintenance released admission");
        });

        await check("Host lease acquisition failure preempts a waiting session", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            var faultHost = new BlockingThrowingAdmissionLeaseHost();
            // The first runtime reserves the registry slot, then waits inside
            // the external lease acquisition. It throws while still owning
            // that slot; quarantine must win before the second host can start.
            var running = Task.Run(async () => await new MacroRuntime().RunAsync(
                program, registry, faultHost));
            await faultHost.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queuedHost = new RecordingHost();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, queuedHost,
                new MacroExecutionOptions { WaitForCapacity = true });
            await WaitForQueuedAsync(registry, 1);
            faultHost.FailNow();
            var failed = await running.WaitAsync(TimeSpan.FromSeconds(4));
            var denied = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(failed.Status == MacroRunStatus.Faulted && failed.ErrorCode == "MM2-E-HOST-LEASE",
                "unsafe host acquisition fault");
            Require(denied.ErrorCode == "MM2-E-HOST-RECOVERY"
                && queuedHost.Trace.Count == 0, "queued run denied before side effects");
            Require(registry.ActivitySnapshot().UnsafeCleanup
                && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                "persistent quarantine and no leaked waiter");
            registry.AcknowledgeCleanupRecovery();
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "host-owner recovery unblocks admission");
        });

        await check("Multiple woken waiters eventually acquire reclaimed slots", async () =>
        {
            var registry = new CommandRegistry(1, 4);
            var program = Compile(registry);
            var borrowed = registry.Acquire(registry.Snapshot());
            var hosts = Enumerable.Range(0, 3).Select(_ => new RecordingHost()).ToArray();
            var pending = hosts.Select(host => new MacroRuntime().RunWithOptionsAsync(program,
                registry, host, new MacroExecutionOptions { WaitForCapacity = true })).ToArray();
            await WaitForQueuedAsync(registry, 3);
            borrowed.Dispose();
            var results = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(4));
            Require(results.All(r => r.Status == MacroRunStatus.Completed)
                && hosts.All(h => h.Trace.SequenceEqual(new[] { "LOG:accepted" })), "all complete once");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0, "all waiters drained");
        });

        await check("FIFO queue admits an earlier waiter before a later waiter", async () =>
        {
            var registry = new CommandRegistry(1, 4);
            var program = Compile(registry);
            var firstHost = new GatedAdmissionHost();
            var secondHost = new GatedAdmissionHost();
            var borrowed = registry.Acquire(registry.Snapshot());
            var options = new MacroExecutionOptions { WaitForCapacity = true };
            var first = new MacroRuntime().RunWithOptionsAsync(program, registry, firstHost, options);
            await WaitForQueuedAsync(registry, 1);
            var second = new MacroRuntime().RunWithOptionsAsync(program, registry, secondHost, options);
            await WaitForQueuedAsync(registry, 2);
            try
            {
                borrowed.Dispose();
                await firstHost.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Require(!secondHost.Started.Task.IsCompleted &&
                    registry.ActivitySnapshot().PendingAdmissionWaiters == 1,
                    "second queued runner cannot leapfrog the first in the registry");
                firstHost.Release();
                Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                    "first completed after release");
                await secondHost.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
                secondHost.Release();
                Require((await second.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                    "second completed after first released its lease");
            }
            finally
            {
                borrowed.Dispose();
                firstHost.Release();
                secondHost.Release();
            }
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                "FIFO queue drains without leaked registrations");
        });

        await check("Immediate arrivals cannot steal a slot reserved for the FIFO head", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var program = Compile(registry);
            var borrowed = registry.Acquire(registry.Snapshot());
            var host = new GatedAdmissionHost();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true });
            await WaitForQueuedAsync(registry, 1);
            try
            {
                borrowed.Dispose();
                // A queued head is scheduled to resume asynchronously, so this
                // immediate attempt races it while the slot is already available.
                var intruder = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
                Require(intruder.ErrorCode == "MM2-E-SESSION-LIMIT",
                    "new immediate run cannot bypass a pending FIFO waiter");
                await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
                Require(registry.ActivitySnapshot().CapacityRefusals == 1,
                    "bypass counts as an immediate refusal without host effects");
            }
            finally
            {
                borrowed.Dispose();
                host.Release();
            }
            Require((await pending.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "reserved queue head eventually runs");
        });

        await check("Maintenance wakes every FIFO waiter even while the active host is held", async () =>
        {
            var registry = new CommandRegistry(1, 4);
            var program = Compile(registry);
            var borrowed = registry.Acquire(registry.Snapshot());
            var hosts = Enumerable.Range(0, 3).Select(_ => new RecordingHost()).ToArray();
            var pending = hosts.Select(host => new MacroRuntime().RunWithOptionsAsync(program,
                registry, host, new MacroExecutionOptions { WaitForCapacity = true })).ToArray();
            await WaitForQueuedAsync(registry, 3);
            var maintenance = registry.BeginMaintenanceAsync();
            try
            {
                var results = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(4));
                Require(results.All(x => x.ErrorCode == "MM2-E-CATALOG-MAINTENANCE"),
                    "all queued runs rejected during maintenance, not just queue head");
                Require(hosts.All(host => host.Trace.Count == 0)
                    && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "maintenance broadcast has no host effect or leaked queue node");
            }
            finally { borrowed.Dispose(); }
            using var lease = await maintenance.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().ActiveSessions == 0, "maintenance only after release");
        });

        await check("FIFO head cancellation forwards a reclaimed slot to its successor", async () =>
        {
            var registry = new CommandRegistry(1, 3);
            var program = Compile(registry);
            using var firstStop = new CancellationTokenSource();
            var borrowed = registry.Acquire(registry.Snapshot());
            var firstHost = new RecordingHost();
            var secondHost = new RecordingHost();
            try
            {
                var first = new MacroRuntime().RunWithOptionsAsync(program, registry, firstHost,
                    new MacroExecutionOptions { WaitForCapacity = true }, firstStop.Token);
                await WaitForQueuedAsync(registry, 1);
                var second = new MacroRuntime().RunWithOptionsAsync(program, registry, secondHost,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await WaitForQueuedAsync(registry, 2);
                firstStop.Cancel();
                Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                    "cancelled head exits");
                Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 1 &&
                    firstHost.Trace.Count == 0, "cancelled head never enters host");
                borrowed.Dispose();
                Require((await second.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed
                    && secondHost.Trace.SequenceEqual(new[] { "LOG:accepted" }),
                    "successor receives released slot");
            }
            finally { borrowed.Dispose(); }
        });

        await check("Independent admission timeout stops only the waiting attempt", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            var host = new RecordingHost();
            using (registry.Acquire(registry.Snapshot()))
            {
                var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                    new MacroExecutionOptions
                    {
                        WaitForCapacity = true,
                        MaxDuration = TimeSpan.FromSeconds(4),
                        MaxAdmissionWait = TimeSpan.FromMilliseconds(60),
                        CaptureTrace = true
                    })
                    .WaitAsync(TimeSpan.FromSeconds(4));
                Require(result.Status == MacroRunStatus.Faulted &&
                    result.ErrorCode == "MM2-E-ADMISSION-TIMEOUT", "specific admission timeout diagnostic");
                Require(result.Trace.Any(e => e.Kind == "AdmissionTimedOut") &&
                    result.Usage.HostOperations == 0 && host.Trace.Count == 0,
                    "timeout emits safe trace without host operation");
                Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "expired waiter removed");
            }
            Require((await new MacroRuntime().RunAsync(program, registry, host)).Status
                == MacroRunStatus.Completed, "independent timeout does not quarantine the registry");
        });

        await check("Timed-out FIFO head does not strand the next waiting macro", async () =>
        {
            var registry = new CommandRegistry(1, 3);
            var program = Compile(registry);
            var borrowed = registry.Acquire(registry.Snapshot());
            var firstHost = new RecordingHost();
            var nextHost = new RecordingHost();
            try
            {
                var first = new MacroRuntime().RunWithOptionsAsync(program, registry, firstHost,
                    new MacroExecutionOptions
                    {
                        WaitForCapacity = true,
                        MaxAdmissionWait = TimeSpan.FromMilliseconds(60)
                    });
                await WaitForQueuedAsync(registry, 1);
                var next = new MacroRuntime().RunWithOptionsAsync(program, registry, nextHost,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await WaitForQueuedAsync(registry, 2);
                Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).ErrorCode ==
                    "MM2-E-ADMISSION-TIMEOUT", "first head times out");
                Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 1 &&
                    firstHost.Trace.Count == 0, "head expiry removes only its own node");
                borrowed.Dispose();
                Require((await next.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed
                    && nextHost.Trace.SequenceEqual(new[] { "LOG:accepted" }),
                    "successor admitted after head timeout");
            }
            finally { borrowed.Dispose(); }
        });

        await check("Execution deadline outranks a longer admission-only timeout", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile(registry);
            using var borrowed = registry.Acquire(registry.Snapshot());
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry,
                new RecordingHost(), new MacroExecutionOptions
                {
                    WaitForCapacity = true,
                    MaxDuration = TimeSpan.FromMilliseconds(70),
                    MaxAdmissionWait = TimeSpan.FromSeconds(2)
                }).WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-TIME-BUDGET", "total run deadline wins");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                "total deadline releases admission node");
        });

        await check("Invalid admission timeout configuration fails before effects", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile(registry);
            var host = new RecordingHost();
            foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1),
                TimeSpan.FromMinutes(11) })
            {
                try
                {
                    await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                        new MacroExecutionOptions { WaitForCapacity = true, MaxAdmissionWait = timeout });
                    throw new InvalidOperationException("Invalid timeout accepted");
                }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxAdmissionWait") { }
            }
            try
            {
                await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                    new MacroExecutionOptions { MaxAdmissionWait = TimeSpan.FromSeconds(1) });
                throw new InvalidOperationException("Ignored timeout accepted");
            }
            catch (ArgumentException ex) when (ex.ParamName == "maxAdmissionWait") { }
            Require(host.Trace.Count == 0 && registry.ActivitySnapshot().ActiveSessions == 0,
                "bad options rejected without acquiring a session");
        });
    }
}

internal sealed class BlockingThrowingAdmissionLeaseHost : IExecutionHost, IExecutionSessionLease
{
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    private readonly TaskCompletionSource<bool> _release =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> Started { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    public IDisposable? TryAcquireSession()
    {
        Started.TrySetResult(true);
        _release.Task.GetAwaiter().GetResult();
        throw new InvalidOperationException("external sensitive details");
    }
    internal void FailNow() => _release.TrySetResult(true);
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}

internal sealed class GatedAdmissionHost : IExecutionHost
{
    private readonly TaskCompletionSource<bool> _release =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> Started { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal void Release() => _release.TrySetResult(true);
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public async Task LogAsync(string message, CancellationToken token)
    {
        Started.TrySetResult(true);
        await _release.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }
}
