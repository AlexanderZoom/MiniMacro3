using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Terminal lifecycle is part of independent Core's public API.</summary>
internal static class CoreConsumerRegistryShutdownChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log 'before'\n", registry);
        if (!compiled.Success) throw new Exception("Core-only compilation failed");
        using var active = registry.Acquire(registry.Snapshot());
        using var cancelled = new CancellationTokenSource();
        var draining = registry.ShutdownAsync(cancelled.Token);
        if (draining.IsCompleted || !registry.ActivitySnapshot().IsShutdown)
            throw new Exception("Terminal shutdown did not drain active Core-only lease");
        cancelled.Cancel();
        try { await draining; throw new Exception("Shutdown wait cancellation ignored"); }
        catch (OperationCanceledException) { }
        active.Dispose();
        await registry.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var host = new ConsumerHost(new List<string>());
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        if (result.ErrorCode != "MM2-E-REGISTRY-SHUTDOWN" ||
            registry.ActivitySnapshot().ActiveSessions != 0)
            throw new Exception("Core-only registry terminal admission was bypassed");
        // An exclusive catalog update remains a live provider lifetime even
        // when the execution session count is already zero.
        var withMaintenance = new CommandRegistry();
        using var update = await withMaintenance.BeginMaintenanceAsync();
        var closing = withMaintenance.ShutdownAsync();
        if (closing.IsCompleted || !withMaintenance.ActivitySnapshot().MaintenanceActive)
            throw new Exception("Core-only shutdown skipped exclusive catalog maintenance");
        update.Dispose();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        if (!withMaintenance.ActivitySnapshot().IsShutdown)
            throw new Exception("Core-only maintenance resumed terminal registry");
        Console.WriteLine("CoreConsumer registry shutdown PASS");
    }
}
