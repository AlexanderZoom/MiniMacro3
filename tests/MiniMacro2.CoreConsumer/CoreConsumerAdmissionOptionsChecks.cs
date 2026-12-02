using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>External consumer proof: Core resource admission needs no Automation or FastFingers.</summary>
internal static class CoreConsumerAdmissionOptionsChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry(maxConcurrentSessions: 1);
        var compiled = new MacroCompiler().Compile("macro Say(x) {\nlog x\n}\n", registry);
        if (!compiled.Success) throw new InvalidOperationException("Core-only compilation failed");
        var hostEvents = new List<string>();
        var host = new ConsumerAdmissionHost(hostEvents);
        var options = new MacroExecutionOptions
        {
            EntryName = "Say",
            EntryArguments = new[] { MacroValue.From("hello") },
            MaxHostOperations = 1,
            CaptureTrace = true
        };
        using (registry.Acquire(registry.Snapshot()))
        {
            var denied = await new MacroRuntime().RunWithOptionsAsync(compiled.Program!,
                registry, host, options);
            if (denied.ErrorCode != "MM2-E-SESSION-LIMIT" || hostEvents.Count != 0
                || registry.ActivitySnapshot().CapacityRefusals != 1)
                throw new InvalidOperationException("Consumer admission denied too late");
        }
        var result = await new MacroRuntime().RunWithOptionsAsync(compiled.Program!,
            registry, host, options);
        if (result.Status != MacroRunStatus.Completed || result.Usage.LogAttempts != 1
            || result.Usage.CompletedHostOperations != 1 || result.Trace.Count == 0
            || !hostEvents.SequenceEqual(new[] { "LOG:hello" }))
            throw new InvalidOperationException("Consumer options policy is not functional");

        // Prove independently compiled Core-only apps can opt into capacity
        // waiting without an Automation reference, parser patch or polling.
        options.WaitForCapacity = true;
        Task<MacroRunResult> queued;
        using (registry.Acquire(registry.Snapshot()))
        {
            queued = new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host, options);
            if (queued.IsCompleted || registry.ActivitySnapshot().PendingAdmissionWaiters != 1
                || hostEvents.Count != 1)
                throw new InvalidOperationException("Consumer queued call entered host too soon");
        }
        var admitted = await queued.WaitAsync(TimeSpan.FromSeconds(4));
        if (admitted.Status != MacroRunStatus.Completed
            || !hostEvents.SequenceEqual(new[] { "LOG:hello", "LOG:hello" })
            || registry.ActivitySnapshot().PendingAdmissionWaiters != 0)
            throw new InvalidOperationException("Consumer queued admission did not drain");

        // A bounded wait is separate from total execution duration; it must
        // never log or reserve host resources when it expires in the queue.
        options.MaxAdmissionWait = TimeSpan.FromMilliseconds(70);
        options.MaxDuration = TimeSpan.FromSeconds(3);
        using (registry.Acquire(registry.Snapshot()))
        {
            var expired = await new MacroRuntime().RunWithOptionsAsync(compiled.Program!,
                registry, host, options).WaitAsync(TimeSpan.FromSeconds(3));
            if (expired.ErrorCode != "MM2-E-ADMISSION-TIMEOUT"
                || expired.Status != MacroRunStatus.Faulted
                || !expired.Trace.Any(e => e.Kind == "AdmissionTimedOut")
                || registry.ActivitySnapshot().PendingAdmissionWaiters != 0
                || hostEvents.Count != 2)
                throw new InvalidOperationException("Core consumer admission deadline isolation failed");
        }
        options.MaxAdmissionWait = null;
        var resumed = await new MacroRuntime().RunWithOptionsAsync(compiled.Program!, registry, host, options);
        if (resumed.Status != MacroRunStatus.Completed || hostEvents.Count != 3)
            throw new InvalidOperationException("Core consumer did not reopen admission after wait expiry");
    }
}

internal sealed class ConsumerAdmissionHost : IExecutionHost
{
    private readonly List<string> _events;
    internal ConsumerAdmissionHost(List<string> events) { _events = events; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public Task WaitAsync(TimeSpan duration, System.Threading.CancellationToken token)
        => Task.CompletedTask;
    public Task LogAsync(string message, System.Threading.CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _events.Add("LOG:" + message);
        return Task.CompletedTask;
    }
}
