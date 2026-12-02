using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Noncooperative plugin/host responses after caller cancellation must not execute effects.</summary>
internal static class LateHostAdmissionCancellationTests
{
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static (CommandRegistry Registry, CompiledProgram Program) Compile()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log \"private-value\"\n", registry);
        Require(compiled.Success, "compile late host test");
        return (registry, compiled.Program!);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Late host lease after owner cancellation is returned without effects", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost();
            using var stop = new CancellationTokenSource();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true, CaptureTrace = true }, stop.Token);
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop.Cancel();
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED"
                && host.LogCount == 0 && host.Gate.Snapshot().ActiveSessions == 0,
                "cancelled owner cannot execute a late physical lease");
            Require(!result.Trace.Any(x => x.Kind == "HostAdmissionGranted")
                && !registry.ActivitySnapshot().UnsafeCleanup && registry.ActivitySnapshot().ActiveSessions == 0,
                "late owner cancellation releases leases safely without a granted trace");
        });

        await check("Late null host admission preserves owner cancellation instead of busy", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost { ReturnNull = true };
            using var stop = new CancellationTokenSource();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true }, stop.Token);
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop.Cancel();
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED"
                && host.LogCount == 0 && host.Gate.Snapshot().ActiveSessions == 0
                && !registry.ActivitySnapshot().UnsafeCleanup, "late null must not become HOST-BUSY");
        });

        await check("Noncooperative late host lease cannot outlive total run budget", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxDuration = TimeSpan.FromMilliseconds(90)
                });
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await Task.Delay(180);
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET"
                && host.Gate.Snapshot().ActiveSessions == 0 && host.LogCount == 0
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "late run deadline must win before effects and drain both leases");
        });

        await check("Maintenance cancellation holds provider lock until late host lease is returned", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true });
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var maintenance = registry.BeginMaintenanceAndCancelAsync();
            Require(!maintenance.IsCompleted, "maintenance must await noncooperative host callback");
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled && host.LogCount == 0
                && host.Gate.Snapshot().ActiveSessions == 0,
                "maintenance cancellation rejects late host grant");
            using (var scope = await maintenance.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(registry.ActivitySnapshot().ActiveSessions == 0
                    && !registry.ActivitySnapshot().UnsafeCleanup,
                    "provider maintenance sees drained safe host release");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "registry reusable after maintenance release");
        });

        await check("Late null host result after total deadline is budget exceeded", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost { ReturnNull = true };
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxDuration = TimeSpan.FromMilliseconds(90)
                });
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await Task.Delay(180);
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-TIME-BUDGET" && host.LogCount == 0
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "null from noncooperative host must not mask run deadline");
        });

        await check("Failed late host lease disposal after owner cancellation quarantines", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost { FailDisposal = true };
            using var stop = new CancellationTokenSource();
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions { WaitForHostCapacity = true }, stop.Token);
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop.Cancel();
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-HOST-LEASE" && host.LogCount == 0
                && registry.ActivitySnapshot().UnsafeCleanup, "ambiguous release quarantines");
            var denied = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
            Require(denied.ErrorCode == "MM2-E-HOST-RECOVERY", "catalog remains quarantined");
            registry.AcknowledgeCleanupRecovery();
        });

        await check("Host-only timeout with late null is diagnosed as timeout", async () =>
        {
            var (registry, program) = Compile();
            var host = new DelayedAdmissionHost { ReturnNull = true };
            var pending = new MacroRuntime().RunWithOptionsAsync(program, registry, host,
                new MacroExecutionOptions
                {
                    WaitForHostCapacity = true,
                    MaxHostAdmissionWait = TimeSpan.FromMilliseconds(70),
                    CaptureTrace = true
                });
            await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await Task.Delay(160);
            host.Complete();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-HOST-ADMISSION-TIMEOUT"
                && result.Trace.Any(x => x.Kind == "HostAdmissionTimedOut")
                && host.LogCount == 0 && !registry.ActivitySnapshot().UnsafeCleanup,
                "host timeout remains distinct from null busy response");
        });
    }
}

internal sealed class DelayedAdmissionHost : IExecutionHost, IAsyncExecutionSessionLease
{
    private readonly TaskCompletionSource<bool> _complete =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> Started { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal HostSessionAdmissionGate Gate { get; } = new HostSessionAdmissionGate(1);
    internal bool ReturnNull { get; set; }
    internal bool FailDisposal { get; set; }
    internal int LogCount { get; private set; }
    internal void Complete() => _complete.TrySetResult(true);
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession() => Gate.TryAcquire();
    public async Task<IDisposable?> AcquireSessionAsync(CancellationToken token)
    {
        Started.TrySetResult(true);
        await _complete.Task.ConfigureAwait(false); // Simulated third-party violation: ignores token.
        if (ReturnNull) return null;
        IDisposable? lease = Gate.TryAcquire();
        return lease == null ? null : new DisposalProbe(lease, () => FailDisposal);
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        LogCount++;
        return Task.CompletedTask;
    }
    private sealed class DisposalProbe : IDisposable
    {
        private readonly IDisposable _lease;
        private readonly Func<bool> _fail;
        internal DisposalProbe(IDisposable lease, Func<bool> fail) { _lease = lease; _fail = fail; }
        public void Dispose()
        {
            _lease.Dispose();
            if (_fail()) throw new InvalidOperationException("private release failure");
        }
    }
}
