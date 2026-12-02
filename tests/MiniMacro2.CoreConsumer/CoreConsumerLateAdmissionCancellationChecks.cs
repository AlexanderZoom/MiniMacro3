using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent Core DLL integration: a noncooperative host cannot restart a cancelled run.</summary>
internal static class CoreConsumerLateAdmissionCancellationChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log \"consumer-private\"\n", registry);
        if (!compiled.Success) throw new InvalidOperationException("consumer compilation failed");
        using var cancellation = new CancellationTokenSource();
        var host = new ConsumerNoncooperativeHost();
        var pending = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
            new MacroExecutionOptions { WaitForHostCapacity = true }, cancellation.Token);
        await host.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        host.Release();
        var stopped = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (stopped.Status != MacroRunStatus.Cancelled || stopped.ErrorCode != "MM2-E-CANCELLED"
            || host.LogCount != 0 || host.Gate.Snapshot().ActiveSessions != 0
            || registry.ActivitySnapshot().ActiveSessions != 0 || registry.ActivitySnapshot().UnsafeCleanup)
            throw new InvalidOperationException("cancelled Core consumer must not execute after late host grant");
        var resumed = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        if (resumed.Status != MacroRunStatus.Completed || host.LogCount != 1)
            throw new InvalidOperationException("safe late release should not quarantine reusable host");
        Console.WriteLine("CoreConsumer late host admission cancellation PASS");
    }
}

internal sealed class ConsumerNoncooperativeHost : IExecutionHost, IAsyncExecutionSessionLease
{
    private readonly TaskCompletionSource<bool> _release =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> Started { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal HostSessionAdmissionGate Gate { get; } = new HostSessionAdmissionGate(1);
    internal int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    internal void Release() => _release.TrySetResult(true);
    public IDisposable? TryAcquireSession() => Gate.TryAcquire();
    public async Task<IDisposable?> AcquireSessionAsync(CancellationToken token)
    {
        Started.TrySetResult(true);
        await _release.Task.ConfigureAwait(false);
        return Gate.TryAcquire();
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        LogCount++;
        return Task.CompletedTask;
    }
}
