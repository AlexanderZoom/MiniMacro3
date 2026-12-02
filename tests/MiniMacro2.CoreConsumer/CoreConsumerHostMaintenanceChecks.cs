using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public Core-only consumer tests host-wide reversible maintenance.</summary>
internal static class CoreConsumerHostMaintenanceChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compilation = new MacroCompiler().Compile("log \"consumer-maintenance\"\n", registry);
        Require(compilation.Success, "compile independent consumer maintenance macro");
        var host = new ConsumerAsyncHost();
        var running = new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        await host.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queued = new MacroRuntime().RunWithOptionsAsync(compilation.Program!, registry, host,
            new MacroExecutionOptions { WaitForHostCapacity = true });
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.Gate.Snapshot().PendingWaiters != 1 && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Require(host.Gate.Snapshot().PendingWaiters == 1, "consumer queued");
        var maintenance = host.Gate.BeginMaintenanceAsync();
        var refused = await queued.WaitAsync(TimeSpan.FromSeconds(5));
        Require(refused.ErrorCode == "MM2-E-HOST-BUSY" && host.Count == 1 &&
            !maintenance.IsCompleted, "consumer queue rejected without effects");
        host.ReleaseFirst();
        Require((await running.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Completed,
            "live consumer run drained");
        using (var exclusive = await maintenance.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Require(host.Gate.Snapshot().IsInMaintenance &&
                host.Gate.Snapshot().ActiveSessions == 0, "public exclusive host lease acquired");
            var blocked = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
            Require(blocked.ErrorCode == "MM2-E-HOST-BUSY", "consumer blocked during host maintenance");
        }
        var resumed = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        Require(resumed.Status == MacroRunStatus.Completed && host.Count == 2 &&
            !host.Gate.Snapshot().IsInMaintenance, "consumer resumed after host maintenance");
        Console.WriteLine("CoreConsumer reversible host maintenance PASS");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
