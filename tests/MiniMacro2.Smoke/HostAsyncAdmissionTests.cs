using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public per-host FIFO gate and opt-in async runtime lease boundary.</summary>
internal static class HostAsyncAdmissionTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static (CommandRegistry Registry, CompiledProgram Program) Compile()
    {
        var registry = new CommandRegistry();
        var compilation = new MacroCompiler().Compile("log \"private-host-value\"\n", registry);
        Require(compilation.Success, "compile log fixture");
        return (registry, compilation.Program!);
    }

    private static async Task AwaitPending(HostSessionAdmissionGate gate, int expected)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (gate.Snapshot().PendingWaiters != expected && DateTime.UtcNow < until)
            await Task.Delay(5);
        Require(gate.Snapshot().PendingWaiters == expected, "pending host FIFO count " + expected);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host FIFO gate validates bounded per-host configuration", () =>
        {
            foreach (var invalid in new[] { -1, 0, 4097 })
            {
                try { _ = new HostSessionAdmissionGate(invalid); throw new Exception("accepted limit"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxConcurrentSessions") { }
                try { _ = new HostSessionAdmissionGate(1, invalid); throw new Exception("accepted queue"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxPendingWaiters") { }
            }
            var gate = new HostSessionAdmissionGate(2, 3);
            var snapshot = gate.Snapshot();
            Require(snapshot.ActiveSessions == 0 && snapshot.SessionLimit == 2
                && snapshot.WaiterLimit == 3 && snapshot.PendingWaiters == 0, "snapshot");
            return Task.CompletedTask;
        });

        await check("Host FIFO gate grants strictly in order and prevents immediate bypass", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 2);
            var owner = gate.TryAcquire();
            Require(owner != null, "first owner");
            var first = gate.AcquireAsync();
            await AwaitPending(gate, 1);
            var second = gate.AcquireAsync();
            await AwaitPending(gate, 2);
            Require(gate.TryAcquire() == null && gate.Snapshot().Refusals == 1,
                "immediate arrival cannot bypass queued sessions");
            Require(await gate.AcquireAsync() == null && gate.Snapshot().Refusals == 2,
                "full queue rejects without allocating an unbounded waiter");
            owner!.Dispose();
            using (var acquiredFirst = await first.WaitAsync(TimeSpan.FromSeconds(4)))
            {
                Require(acquiredFirst != null && !second.IsCompleted &&
                    gate.Snapshot().ActiveSessions == 1, "head owns the only host slot");
            }
            using (var acquiredSecond = await second.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(acquiredSecond != null, "successor receives slot after head release");
            owner.Dispose(); // Double dispose cannot underflow active counter.
            Require(gate.Snapshot().ActiveSessions == 0 && gate.Snapshot().PendingWaiters == 0,
                "all host slots and queue nodes reclaimed");
        });

        await check("Host FIFO cancellation forwards capacity and isolates another host", async () =>
        {
            var gate = new HostSessionAdmissionGate(1, 3);
            var unrelated = new HostSessionAdmissionGate(1);
            using var firstOwner = gate.TryAcquire();
            using var unrelatedOwner = unrelated.TryAcquire();
            using var stop = new CancellationTokenSource();
            var first = gate.AcquireAsync(stop.Token);
            await AwaitPending(gate, 1);
            var second = gate.AcquireAsync();
            await AwaitPending(gate, 2);
            stop.Cancel();
            try { await first.WaitAsync(TimeSpan.FromSeconds(4)); throw new Exception("cancel ignored"); }
            catch (OperationCanceledException) { }
            Require(gate.Snapshot().PendingWaiters == 1 && unrelated.Snapshot().ActiveSessions == 1,
                "only canceled head removed");
            firstOwner!.Dispose();
            using var secondOwner = await second.WaitAsync(TimeSpan.FromSeconds(4));
            Require(secondOwner != null && unrelated.TryAcquire() == null,
                "remaining head admitted without touching another host");
        });

        await check("Host gate permits configured parallelism but caps additional arrivals", async () =>
        {
            var gate = new HostSessionAdmissionGate(2, 1);
            using var first = gate.TryAcquire();
            using var second = gate.TryAcquire();
            Require(first != null && second != null && gate.Snapshot().ActiveSessions == 2,
                "exact two host leases");
            var third = gate.AcquireAsync();
            await AwaitPending(gate, 1);
            Require(gate.TryAcquire() == null && await gate.AcquireAsync() == null,
                "bounded third waiter");
            first!.Dispose();
            using var thirdLease = await third.WaitAsync(TimeSpan.FromSeconds(4));
            Require(thirdLease != null && gate.Snapshot().ActiveSessions == 2,
                "reclaimed one slot without exceeding configured parallelism");
        });

        await check("Legacy runtime host lease remains immediate when opt-in disabled", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var denied = await new MacroRuntime().RunAsync(program, registry, host);
            Require(denied.ErrorCode == "MM2-E-HOST-BUSY" && host.Gate.Snapshot().PendingWaiters == 0,
                "old RunAsync cannot silently wait");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "old immediate lease released");
        });

        await check("Opt-in runtime waits for host FIFO slot without premature effects", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queued = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true, CaptureTrace = true });
            await AwaitPending(host.Gate, 1);
            Require(host.LogCount == 1 && registry.ActivitySnapshot().ActiveSessions == 2,
                "queued host session has no effects, but owns its registry lifetime");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "first completed");
            var result = await queued.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Completed && host.LogCount == 2,
                "second host callback starts only after first cleanup");
            Require(result.Trace.Count(x => x.Kind == "HostAdmissionRequested") == 1
                && result.Trace.Count(x => x.Kind == "HostAdmissionGranted") == 1
                && result.Trace.All(x => !x.Kind.Contains("private-host-value")),
                "safe opt-in admission trace contains no argument data");
            Require(host.Gate.Snapshot().ActiveSessions == 0
                && registry.ActivitySnapshot().ActiveSessions == 0, "no leaked host or registry lease");
        });

        await check("Runtime host FIFO saturation refuses excess run without host effects", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queued = Enumerable.Range(0, 3).Select(_ =>
                new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                    new MacroExecutionOptions { WaitForHostCapacity = true })).ToArray();
            await AwaitPending(host.Gate, 3);
            var refused = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            Require(refused.ErrorCode == "MM2-E-HOST-BUSY" && refused.Usage.HostOperations == 0
                && host.LogCount == 1 && host.Gate.Snapshot().Refusals >= 1,
                "queue saturation rejects only excess attempt");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "original completes");
            var results = await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(4));
            Require(results.All(x => x.Status == MacroRunStatus.Completed) && host.LogCount == 4
                && host.Gate.Snapshot().PendingWaiters == 0
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "all accepted host waiters drain with exactly one effect each");
        });

        await check("Host queue timeout leaves running host untouched and reusable", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var timed = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxHostAdmissionWait = TimeSpan.FromMilliseconds(65),
                    CaptureTrace = true
                })
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(timed.Status == MacroRunStatus.Faulted &&
                timed.ErrorCode == "MM2-E-HOST-ADMISSION-TIMEOUT" &&
                timed.Trace.Any(x => x.Kind == "HostAdmissionTimedOut") && timed.Usage.HostOperations == 0,
                "host-only timeout diagnosed without effects");
            Require(host.LogCount == 1 && host.Gate.Snapshot().PendingWaiters == 0
                && !registry.ActivitySnapshot().UnsafeCleanup, "timeout is not unsafe cleanup");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "first run unaffected");
            Require((await new MacroRuntime().RunAsync(program, registry, host)).Status
                == MacroRunStatus.Completed, "host reusable after queue timeout");
        });

        await check("Late noncooperative host grant cannot bypass its expired deadline", async () =>
        {
            var (registry, program) = Compile();
            var host = new LateGrantAsyncHost();
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxHostAdmissionWait = TimeSpan.FromMilliseconds(35),
                    CaptureTrace = true
                })
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-HOST-ADMISSION-TIMEOUT"
                && result.Trace.Any(x => x.Kind == "HostAdmissionTimedOut")
                && host.LogCount == 0 && host.Gate.Snapshot().ActiveSessions == 0,
                "late lease disposed and no host callback started");
            Require(!registry.ActivitySnapshot().UnsafeCleanup
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "safe late release does not quarantine");
        });

        await check("Failed late host grant disposal quarantines before any next execution", async () =>
        {
            var (registry, program) = Compile();
            var host = new LateGrantAsyncHost { ThrowOnDispose = true };
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxHostAdmissionWait = TimeSpan.FromMilliseconds(35)
                })
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-HOST-LEASE" &&
                registry.ActivitySnapshot().UnsafeCleanup && host.LogCount == 0,
                "ambiguous late release quarantined");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).ErrorCode
                == "MM2-E-HOST-RECOVERY", "subsequent host access denied");
            registry.AcknowledgeCleanupRecovery();
        });

        await check("Owner cancellation and total deadline stop pending host admission", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            using var ownerStop = new CancellationTokenSource();
            var cancelled = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true }, ownerStop.Token);
            await AwaitPending(host.Gate, 1);
            ownerStop.Cancel();
            Require((await cancelled.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "owner cancellation preempts host wait");
            var expired = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxDuration = TimeSpan.FromMilliseconds(65),
                    MaxHostAdmissionWait = TimeSpan.FromSeconds(2)
                }).WaitAsync(TimeSpan.FromSeconds(4));
            Require(expired.Status == MacroRunStatus.BudgetExceeded &&
                expired.ErrorCode == "MM2-E-TIME-BUDGET" && host.LogCount == 1,
                "overall deadline outranks longer host-only timeout");
            Require(host.Gate.Snapshot().PendingWaiters == 0, "cancel and timeout drained host queue");
            host.ReleaseFirst();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "original session remains valid");
        });

        await check("Maintenance cancellation drains host admission before provider unload", async () =>
        {
            var (registry, program) = Compile();
            var host = new AsyncGateHost();
            var first = new MacroRuntime().RunAsync(program, registry, host);
            await host.FirstLogStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var queued = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            await AwaitPending(host.Gate, 1);
            var maintenance = registry.BeginMaintenanceAndCancelAsync();
            var denied = await queued.WaitAsync(TimeSpan.FromSeconds(4));
            Require(denied.Status == MacroRunStatus.Cancelled && host.LogCount == 1,
                "maintenance stops host waiter before external effect");
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "active host callback cooperates with maintenance cancellation");
            using (var update = await maintenance.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(registry.ActivitySnapshot().ActiveSessions == 0 &&
                    host.Gate.Snapshot().ActiveSessions == 0, "maintenance waits for both lease layers");
            Require((await new MacroRuntime().RunAsync(program, registry, host)).Status
                == MacroRunStatus.Completed, "host works after maintenance");
        });

        await check("Unsupported host async contract and invalid options reject before effects", async () =>
        {
            var (registry, program) = Compile();
            var ordinary = new RecordingHost();
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, ordinary,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            Require(result.ErrorCode == "MM2-E-HOST-ASYNC-UNSUPPORTED" && ordinary.Trace.Count == 0,
                "unsupported host cannot execute under false assumption");
            foreach (var invalid in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1),
                TimeSpan.FromMinutes(11) })
            {
                try
                {
                    await new MacroRuntime().RunWithOptionsAsync(program, registry, ordinary,
                        new MacroExecutionOptions
                        {
                            WaitForHostCapacity = true,
                            MaxHostAdmissionWait = invalid
                        });
                    throw new Exception("invalid host wait accepted");
                }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxHostAdmissionWait") { }
            }
            try
            {
                await new MacroRuntime().RunWithOptionsAsync(program, registry, ordinary,
                    new MacroExecutionOptions { MaxHostAdmissionWait = TimeSpan.FromSeconds(1) });
                throw new Exception("host wait ignored without opt-in");
            }
            catch (ArgumentException ex) when (ex.ParamName == "maxHostAdmissionWait") { }
            Require(registry.ActivitySnapshot().ActiveSessions == 0 && ordinary.Trace.Count == 0,
                "no leaked slot or side effects");
        });

        await check("Immediate host cancellation exception still quarantines unknown physical lease", async () =>
        {
            var (registry, program) = Compile();
            using var stop = new CancellationTokenSource();
            var host = new CancelingImmediateLeaseHost(stop);
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: stop.Token);
            Require(result.Status == MacroRunStatus.Cancelled &&
                registry.ActivitySnapshot().UnsafeCleanup && host.LogCount == 0,
                "owner cancellation cannot mask ambiguous immediate host reservation");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).ErrorCode
                == "MM2-E-HOST-RECOVERY", "quarantine blocks next session");
            registry.AcknowledgeCleanupRecovery();
        });

        await check("Throwing async host admission quarantines catalog and redacts details", async () =>
        {
            var (registry, program) = Compile();
            var bad = new ThrowingAsyncGateHost();
            var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, bad,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            Require(result.ErrorCode == "MM2-E-HOST-LEASE" &&
                !result.ErrorMessage.Contains("private") && registry.ActivitySnapshot().UnsafeCleanup,
                "ambiguous async lease quarantined");
            var denied = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
            Require(denied.ErrorCode == "MM2-E-HOST-RECOVERY", "no new host effects during quarantine");
            registry.AcknowledgeCleanupRecovery();
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "explicit host-owner recovery restores registry");
        });
    }
}

internal sealed class AsyncGateHost : IExecutionHost, IAsyncExecutionSessionLease, IExecutionCleanup
{
    internal HostSessionAdmissionGate Gate { get; } = new HostSessionAdmissionGate(1, 3);
    internal TaskCompletionSource<bool> FirstLogStarted { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _releaseFirst =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _logs;
    internal int LogCount => Volatile.Read(ref _logs);
    internal void ReleaseFirst() => _releaseFirst.TrySetResult(true);
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession() => Gate.TryAcquire();
    public Task<IDisposable?> AcquireSessionAsync(CancellationToken token) => Gate.AcquireAsync(token);
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public async Task LogAsync(string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _logs) == 1)
        {
            FirstLogStarted.TrySetResult(true);
            await _releaseFirst.Task.WaitAsync(token);
        }
    }
    public Task CleanupAsync(CancellationToken token) => Task.CompletedTask;
}

internal sealed class ThrowingAsyncGateHost : IExecutionHost, IAsyncExecutionSessionLease
{
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession() => throw new InvalidOperationException("private immediate");
    public Task<IDisposable?> AcquireSessionAsync(CancellationToken token)
        => throw new InvalidOperationException("private async reservation");
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}

internal sealed class LateGrantAsyncHost : IExecutionHost, IAsyncExecutionSessionLease
{
    internal HostSessionAdmissionGate Gate { get; } = new HostSessionAdmissionGate(1);
    internal bool ThrowOnDispose { get; set; }
    internal int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession() => Gate.TryAcquire();
    public async Task<IDisposable?> AcquireSessionAsync(CancellationToken token)
    {
        // Deliberately noncooperative external callback. Core cannot abandon
        // this task, but must refuse to execute its late granted lease.
        await Task.Delay(110);
        var lease = Gate.TryAcquire();
        return lease == null ? null : new LateLease(lease, () => ThrowOnDispose);
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
    private sealed class LateLease : IDisposable
    {
        private readonly IDisposable _lease;
        private readonly Func<bool> _throwOnDispose;
        internal LateLease(IDisposable lease, Func<bool> throwOnDispose)
        {
            _lease = lease;
            _throwOnDispose = throwOnDispose;
        }
        public void Dispose()
        {
            _lease.Dispose();
            if (_throwOnDispose()) throw new InvalidOperationException("private release failure");
        }
    }
}

internal sealed class CancelingImmediateLeaseHost : IExecutionHost, IExecutionSessionLease
{
    private readonly CancellationTokenSource _owner;
    internal CancelingImmediateLeaseHost(CancellationTokenSource owner) { _owner = owner; }
    internal int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession()
    {
        _owner.Cancel();
        throw new OperationCanceledException(_owner.Token);
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
}
