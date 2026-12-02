using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent public-API consumer for host FIFO admission (Core only).</summary>
internal static class CoreConsumerAsyncAdmissionChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log \"consumer-async\"\n", registry);
        Require(compiled.Success, "compile independent async host consumer");
        var host = new ConsumerAsyncHost();
        var running = new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        await host.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
            new MacroExecutionOptions
            {
                WaitForHostCapacity = true,
                MaxHostAdmissionWait = TimeSpan.FromSeconds(3),
                CaptureTrace = true
            });
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (host.Gate.Snapshot().PendingWaiters != 1 && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Require(host.Gate.Snapshot().PendingWaiters == 1 && host.Count == 1,
            "Core-only consumer queues without early effects");
        host.ReleaseFirst();
        Require((await running.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Completed,
            "Core-only first host session completes");
        var completed = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Require(completed.Status == MacroRunStatus.Completed && host.Count == 2
            && completed.Trace.Any(x => x.Kind == "HostAdmissionGranted"),
            "Core-only public async host admission and safe telemetry");
        Require(host.Gate.Snapshot().ActiveSessions == 0 &&
            registry.ActivitySnapshot().ActiveSessions == 0,
            "Core-only host and registry sessions drain");
        Console.WriteLine("CoreConsumer async host FIFO admission PASS");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}

internal sealed class ConsumerAsyncHost : IExecutionHost, IAsyncExecutionSessionLease, IExecutionCleanup
{
    internal HostSessionAdmissionGate Gate { get; } = new HostSessionAdmissionGate(1, 2);
    internal TaskCompletionSource<bool> FirstStarted { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _release =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _count;
    internal int Count => Volatile.Read(ref _count);
    internal void ReleaseFirst() => _release.TrySetResult(true);
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public IDisposable? TryAcquireSession() => Gate.TryAcquire();
    public Task<IDisposable?> AcquireSessionAsync(CancellationToken token) => Gate.AcquireAsync(token);
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public async Task LogAsync(string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _count) == 1)
        {
            FirstStarted.TrySetResult(true);
            await _release.Task.WaitAsync(token);
        }
    }
    public Task CleanupAsync(CancellationToken token) => Task.CompletedTask;
}
