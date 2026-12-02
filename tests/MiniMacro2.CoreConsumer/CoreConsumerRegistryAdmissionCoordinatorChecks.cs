using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent executable ABI proof of registry-owned FIFO policy.</summary>
internal static class CoreConsumerRegistryAdmissionCoordinatorChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry(maxConcurrentSessions: 1, maxAdmissionWaiters: 1);
        var compiled = new MacroCompiler().Compile("log \"independent\"\n", registry);
        Require(compiled.Success, "Core-only compile");
        var events = new List<string>();
        var host = new ConsumerAdmissionHost(events);
        var borrowed = registry.Acquire(registry.Snapshot());
        try
        {
            using var cancellation = new CancellationTokenSource();
            var queued = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true }, cancellation.Token);
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (registry.ActivitySnapshot().PendingAdmissionWaiters != 1 && DateTime.UtcNow < deadline)
                await Task.Delay(5).ConfigureAwait(false);
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 1,
                "one independent Core FIFO waiter");
            var refused = await new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true });
            Require(refused.ErrorCode == "MM2-E-SESSION-QUEUE-LIMIT"
                && registry.ActivitySnapshot().AdmissionWaitRefusals == 1
                && registry.ActivitySnapshot().CapacityRefusals == 0
                && events.Count == 0, "full queue refuses without running host");
            cancellation.Cancel();
            var cancelled = await queued.WaitAsync(TimeSpan.FromSeconds(4));
            Require(cancelled.Status == MacroRunStatus.Cancelled
                && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                "cancelled FIFO waiter leaves no queue node");
        }
        finally { borrowed.Dispose(); }

        var done = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(done.Status == MacroRunStatus.Completed
            && events.SequenceEqual(new[] { "LOG:independent" }), "normal execution resumes after FIFO cleanup");
        await registry.ShutdownAsync();
        var terminal = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
        Require(terminal.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN" && events.Count == 1
            && registry.ActivitySnapshot().ActiveSessions == 0,
            "Core-only shutdown blocks admission permanently");
        Console.WriteLine("CoreConsumer registry admission coordination PASS");
    }

    private static void Require(bool value, string description)
    {
        if (!value) throw new InvalidOperationException(description);
    }
}
