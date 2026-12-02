using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Positive, denial, cancellation and recovery tests for independent Core sessions.</summary>
internal static class ExecutionAdmissionOptionsTests
{
    private static void Require(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static CompiledProgram Compile(string script, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(script, registry);
        Require(result.Success, "compile " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Concurrent session default and host-owned admission bounds", () =>
        {
            var standard = new CommandRegistry();
            Require(standard.ConcurrentSessionLimit == CommandRegistry.DefaultConcurrentSessionLimit
                && standard.ConcurrentSessionLimit == 128, "bounded default");
            Require(new CommandRegistry(1).ConcurrentSessionLimit == 1
                && new CommandRegistry(4096).ConcurrentSessionLimit == 4096, "valid custom capacities");
            foreach (int limit in new[] { 0, -1, 4097, int.MaxValue })
            {
                try { _ = new CommandRegistry(limit); throw new Exception("accepted invalid capacity"); }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName == "maxConcurrentSessions") { }
            }
            return Task.CompletedTask;
        });
        await check("Saturation denies the next session without host access or quarantine", async () =>
        {
            var registry = new CommandRegistry(2);
            var program = Compile("wait 5s\nlog \"bad\"\n", registry);
            var firstHost = new AdmissionWaitHost();
            var secondHost = new AdmissionWaitHost();
            using var firstStop = new CancellationTokenSource();
            using var secondStop = new CancellationTokenSource();
            var first = new MacroRuntime().RunAsync(program, registry, firstHost,
                cancellationToken: firstStop.Token);
            var second = new MacroRuntime().RunAsync(program, registry, secondHost,
                cancellationToken: secondStop.Token);
            await Task.WhenAll(firstHost.WaitStarted.Task, secondHost.WaitStarted.Task)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().ActiveSessions == 2, "two active callbacks");
            var deniedHost = new RecordingHost();
            var denied = await new MacroRuntime().RunAsync(program, registry, deniedHost);
            Require(denied.Status == MacroRunStatus.Faulted
                && denied.ErrorCode == "MM2-E-SESSION-LIMIT"
                && deniedHost.Trace.Count == 0 && deniedHost.WaitCount == 0,
                "no effects after capacity refusal");
            Require(registry.ActivitySnapshot().SessionLimit == 2
                && registry.ActivitySnapshot().AvailableSessionSlots == 0
                && registry.ActivitySnapshot().CapacityRefusals == 1,
                "capacity snapshot and refused-attempt counter");
            Require(registry.ActivitySnapshot().ActiveSessions == 2
                && !registry.ActivitySnapshot().UnsafeCleanup, "refusal is not quarantine");
            firstStop.Cancel();
            Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "cancelled session drained");
            Require(registry.ActivitySnapshot().ActiveSessions == 1
                && registry.ActivitySnapshot().AvailableSessionSlots == 1,
                "one slot was reclaimed");
            var acceptedHost = new RecordingHost();
            var accepted = await new MacroRuntime().RunAsync(program, registry, acceptedHost);
            Require(accepted.Status == MacroRunStatus.Completed
                && acceptedHost.Trace.SequenceEqual(new[] { "LOG:bad" }), "admission reopened");
            secondStop.Cancel();
            Require((await second.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "second session drained");
            Require(registry.ActivitySnapshot().ActiveSessions == 0
                && registry.ActivitySnapshot().AvailableSessionSlots == 2
                && registry.ActivitySnapshot().CapacityRefusals == 1, "no leaked leases");
        });
        await check("Explicit registry leases also count against session capacity", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile("log \"ok\"\n", registry);
            using (registry.Acquire(registry.Snapshot()))
            {
                var host = new RecordingHost();
                var blocked = await new MacroRuntime().RunAsync(program, registry, host);
                Require(blocked.ErrorCode == "MM2-E-SESSION-LIMIT" && host.Trace.Count == 0,
                    "borrowed lease prevents racing execution");
            }
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "borrowed lease release restores admission");
        });
        await check("Stale compiled snapshot has priority over saturated admission", async () =>
        {
            var registry = new CommandRegistry(1);
            var stale = Compile("log \"never\"\n", registry);
            registry.Register(new CommandDescriptor("new.provider", "1", "noop", "noop",
                CommandKind.Action, 0, 0, "", (arguments, token) =>
                    Task.FromResult(MacroValue.Unit)));
            using (registry.Acquire(registry.Snapshot()))
            {
                var host = new RecordingHost();
                var result = await new MacroRuntime().RunAsync(stale, registry, host);
                Require(result.Status == MacroRunStatus.CatalogMismatch
                    && result.ErrorCode == "MM2-E-CATALOG"
                    && registry.ActivitySnapshot().CapacityRefusals == 0
                    && host.Trace.Count == 0, "stale program cannot be confused with capacity limit");
            }
        });
        await check("Precancelled attempt does not consume or refuse a saturated slot", async () =>
        {
            var registry = new CommandRegistry(1);
            var program = Compile("log \"never\"\n", registry);
            using (registry.Acquire(registry.Snapshot()))
            using (var stopped = new CancellationTokenSource())
            {
                stopped.Cancel();
                var host = new RecordingHost();
                var result = await new MacroRuntime().RunAsync(program, registry, host,
                    cancellationToken: stopped.Token);
                Require(result.Status == MacroRunStatus.Cancelled
                    && registry.ActivitySnapshot().ActiveSessions == 1
                    && registry.ActivitySnapshot().CapacityRefusals == 0
                    && host.Trace.Count == 0, "preflight cancellation does not attempt admission");
            }
        });
        await check("Maintenance cancellation drains bounded sessions and closes admission", async () =>
        {
            var registry = new CommandRegistry(2);
            var program = Compile("wait 5s\n", registry);
            var hostA = new AdmissionWaitHost();
            var hostB = new AdmissionWaitHost();
            var a = new MacroRuntime().RunAsync(program, registry, hostA);
            var b = new MacroRuntime().RunAsync(program, registry, hostB);
            await Task.WhenAll(hostA.WaitStarted.Task, hostB.WaitStarted.Task)
                .WaitAsync(TimeSpan.FromSeconds(4));
            using (var permit = await registry.BeginMaintenanceAndCancelAsync()
                .WaitAsync(TimeSpan.FromSeconds(4)))
            {
                Require(registry.ActivitySnapshot().MaintenanceActive
                    && registry.ActivitySnapshot().ActiveSessions == 0, "drained before maintenance permit");
                var denied = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
                Require(denied.ErrorCode == "MM2-E-CATALOG-MAINTENANCE"
                    && registry.ActivitySnapshot().CapacityRefusals == 0,
                    "maintenance refusal is not a capacity refusal");
            }
            Require((await a).Status == MacroRunStatus.Cancelled
                && (await b).Status == MacroRunStatus.Cancelled, "both callbacks cancelled");
            Require((await new MacroRuntime().RunAsync(program, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed, "open after maintenance");
        });
        await check("Separate registries have independent admission budgets", async () =>
        {
            var one = new CommandRegistry(1);
            var two = new CommandRegistry(1);
            var p1 = Compile("log \"one\"\n", one);
            var p2 = Compile("log \"two\"\n", two);
            using (one.Acquire(one.Snapshot()))
            {
                var otherHost = new RecordingHost();
                var other = await new MacroRuntime().RunAsync(p2, two, otherHost);
                Require(other.Status == MacroRunStatus.Completed && otherHost.Trace.Count == 1,
                    "no cross-registry saturation");
                var blocked = await new MacroRuntime().RunAsync(p1, one, new RecordingHost());
                Require(blocked.ErrorCode == "MM2-E-SESSION-LIMIT", "first registry remains saturated");
            }
        });
        await check("Options API preserves legacy budget denial and trace semantics", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log \"one\"\nlog \"two\"\n", registry);
            var host = new RecordingHost();
            var options = new MacroExecutionOptions { MaxHostOperations = 1, CaptureTrace = true };
            var bounded = await new MacroRuntime().RunWithOptionsAsync(program, registry, host, options);
            Require(bounded.Status == MacroRunStatus.BudgetExceeded
                && bounded.ErrorCode == "MM2-E-HOST-BUDGET"
                && host.Trace.SequenceEqual(new[] { "LOG:one" }), "identical host quota");
            Require(bounded.Usage.HostOperations == 1 && bounded.Usage.LogAttempts == 1
                && bounded.Trace.Count > 0 && bounded.RunId != Guid.Empty, "observability maintained");
            var legacy = await new MacroRuntime().RunAsync(program, registry, new RecordingHost(),
                maxHostOperations: 1, captureTrace: true);
            Require(legacy.Status == bounded.Status && legacy.ErrorCode == bounded.ErrorCode,
                "old overload semantics preserved");
        });
        await check("Options API cannot relax host, time or lexical resource limits", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log \"safe\"\n", registry);
            foreach (var invalid in new[] {
                new MacroExecutionOptions { StepLimit = 1_000_001 },
                new MacroExecutionOptions { MaxDuration = TimeSpan.FromMinutes(11) },
                new MacroExecutionOptions { MaxHostOperations = 10_001 },
                new MacroExecutionOptions { MaxLiveBindings = 4097 },
                new MacroExecutionOptions { MaxRequestedWait = TimeSpan.Zero },
                new MacroExecutionOptions { MaxLiveStringBytes = 8_388_609 }
            })
            {
                var host = new RecordingHost();
                try
                {
                    await new MacroRuntime().RunWithOptionsAsync(program, registry, host, invalid);
                    throw new Exception("relaxed limit was accepted");
                }
                catch (ArgumentOutOfRangeException) { }
                Require(host.Trace.Count == 0, "rejected options cannot have effects");
            }
            try
            {
                await new MacroRuntime().RunWithOptionsAsync(program, registry,
                    new RecordingHost(), null!);
                throw new Exception("null options accepted");
            }
            catch (ArgumentNullException) { }
        });
        await check("Named options snapshot entry values before asynchronous execution", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("macro Notify(message) {\nwait 100ms\nlog message\n}\n", registry);
            var values = new[] { MacroValue.From("before") };
            var options = new MacroExecutionOptions
            {
                EntryName = "Notify",
                EntryArguments = values,
                CaptureTrace = true
            };
            var host = new AdmissionWaitHost();
            var running = new MacroRuntime().RunWithOptionsAsync(program, registry, host, options);
            await host.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            values[0] = MacroValue.From("after");
            options.EntryName = "Different";
            options.MaxHostOperations = 1;
            host.Release();
            var result = await running.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Completed
                && host.Messages.SequenceEqual(new[] { "before" }) && result.Trace.Count > 0,
                "invocation copied entry values and options");
        });
    }
}

/// <summary>Cooperative blocking host that never sends physical input.</summary>
internal sealed class AdmissionWaitHost : IExecutionHost
{
    private readonly TaskCompletionSource<bool> _released =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> WaitStarted { get; } =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    internal List<string> Messages { get; } = new List<string>();
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public async Task WaitAsync(TimeSpan duration, CancellationToken token)
    {
        WaitStarted.TrySetResult(true);
        await _released.Task.WaitAsync(token).ConfigureAwait(false);
    }
    public Task LogAsync(string message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Messages.Add(message);
        return Task.CompletedTask;
    }
    internal void Release() => _released.TrySetResult(true);
}
