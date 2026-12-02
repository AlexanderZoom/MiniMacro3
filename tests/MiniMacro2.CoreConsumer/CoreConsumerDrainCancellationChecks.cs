using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Core-only public-contract check; no reference to Automation or FastFingers.</summary>
internal static class CoreConsumerDrainCancellationChecks
{
    internal static async Task RunAsync()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var registry = new CommandRegistry();
        await ExpectCancelled(registry.ShutdownAsync(cancelled.Token));
        if (!registry.ActivitySnapshot().IsShutdown)
            throw new InvalidOperationException("Core shutdown was undone by a cancelled observer");
        await registry.ShutdownAsync();
        await ExpectCancelled(registry.ShutdownAsync(cancelled.Token));

        var gate = new HostSessionAdmissionGate(1);
        await ExpectCancelled(gate.ShutdownAsync(cancelled.Token));
        if (!gate.Snapshot().IsShutdown)
            throw new InvalidOperationException("Host gate shutdown was undone by cancellation");
        await gate.ShutdownAsync();
        await ExpectCancelled(gate.ShutdownAsync(cancelled.Token));

        var maintaining = new CommandRegistry(1);
        using (var running = maintaining.Acquire(maintaining.Snapshot()))
        using (var observer = new CancellationTokenSource())
        {
            var pending = maintaining.BeginMaintenanceAsync(observer.Token);
            if (!maintaining.ActivitySnapshot().MaintenanceActive)
                throw new InvalidOperationException("Registry did not close admission for maintenance");
            observer.Cancel();
            await ExpectCancelled(pending);
            if (maintaining.ActivitySnapshot().MaintenanceActive)
                throw new InvalidOperationException("Cancelled maintenance retained its lease");
        }
        using (var resumed = maintaining.Acquire(maintaining.Snapshot()))
            if (maintaining.ActivitySnapshot().ActiveSessions != 1)
                throw new InvalidOperationException("Cancelled maintenance prevented later admission");

        var compiled = new MacroCompiler().Compile("log \"not-executed\"\n", registry);
        if (!compiled.Success || compiled.Program == null)
            throw new InvalidOperationException("Core-only script did not compile");
        var output = new List<string>();
        var result = await new MacroRuntime().RunAsync(compiled.Program, registry, new ConsumerHost(output));
        if (result.ErrorCode != "MM2-E-REGISTRY-SHUTDOWN" || output.Count != 0)
            throw new InvalidOperationException("Core-only closed registry allowed host effects");
        Console.WriteLine("CoreConsumer drain cancellation PASS");
    }

    private static async Task ExpectCancelled(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("An already cancelled drain reported success");
        }
        catch (OperationCanceledException) { }
    }
}
