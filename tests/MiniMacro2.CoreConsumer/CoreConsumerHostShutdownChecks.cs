using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent public Core-only consumer verifies host shutdown lifecycle.</summary>
internal static class CoreConsumerHostShutdownChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log \"core-consumer-shutdown\"\n", registry);
        Require(compiled.Success, "compile consumer host shutdown");
        var host = new ConsumerAsyncHost();
        var active = new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        await host.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
            new MacroExecutionOptions { WaitForHostCapacity = true });
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (host.Gate.Snapshot().PendingWaiters != 1 && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Require(host.Gate.Snapshot().PendingWaiters == 1, "queued consumer session");
        var shutdown = host.Gate.ShutdownAsync();
        var rejected = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Require(rejected.ErrorCode == "MM2-E-HOST-BUSY" && host.Count == 1
            && !shutdown.IsCompleted && host.Gate.Snapshot().IsShutdown,
            "shutdown rejects queued consumer without effects");
        host.ReleaseFirst();
        Require((await active.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Completed,
            "running consumer callback completes");
        await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
        Require(host.Gate.Snapshot().ActiveSessions == 0 && host.Gate.Snapshot().PendingWaiters == 0,
            "Core-only shutdown drains all sessions");
        var later = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(later.ErrorCode == "MM2-E-HOST-BUSY" && host.Count == 1,
            "closed consumer host refuses future effects");
        // A maintenance lease keeps a provider callback/lifecycle window alive
        // even when no physical session is currently executing.
        var maintained = new HostSessionAdmissionGate(1);
        using var update = await maintained.BeginMaintenanceAsync();
        var closing = maintained.ShutdownAsync();
        Require(!closing.IsCompleted && maintained.Snapshot().IsInMaintenance,
            "Core-only physical maintenance must delay provider unload");
        update.Dispose();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Require(maintained.Snapshot().IsShutdown && maintained.TryAcquire() == null,
            "Core-only host maintenance did not reopen terminal gate");
        Console.WriteLine("CoreConsumer host shutdown and drain PASS");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
