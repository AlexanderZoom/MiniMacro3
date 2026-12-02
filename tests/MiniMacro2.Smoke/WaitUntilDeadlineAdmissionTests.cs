using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Deadline admission checks against a deterministic, non-physical host.</summary>
internal static class WaitUntilDeadlineAdmissionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Overrunning host wait cannot invoke a plugin predicate after timeout", async () =>
        {
            var host = new DeadlineHost { WaitOverrun = TimeSpan.FromMilliseconds(50) };
            var result = await Execute(host, "log text(waituntil(probe(), 30ms, 10ms))\n");
            Require(result.Status == MacroRunStatus.Completed, "timeout must complete normally");
            Require(host.Probes == 1 && host.Waits == 1 && host.Time == TimeSpan.FromMilliseconds(60),
                "host received exactly one predicate and one bounded wait");
            Require(host.Messages.SequenceEqual(new[] { "false" }) && host.Cleanups == 1,
                "one false result and one cleanup");
        });
        await check("Exact timeout after a wait skips expired callback", async () =>
        {
            var host = new DeadlineHost();
            var result = await Execute(host, "log text(waituntil(probe(), 20ms, 20ms))\n");
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 1 && host.Waits == 1,
                "no predicate invoked after the deadline");
            Require(host.Messages.SequenceEqual(new[] { "false" }), "timeout is false");
        });
        await check("Predicate before deadline can still succeed", async () =>
        {
            var host = new DeadlineHost { SucceedOnProbe = 2 };
            var result = await Execute(host, "log text(waituntil(probe(), 20ms, 10ms))\n");
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 2 && host.Waits == 1,
                "second probe remains eligible before timeout");
            Require(host.Messages.SequenceEqual(new[] { "true" }), "positive result preserved");
        });
        await check("Slow predicate success after timeout does not count", async () =>
        {
            var host = new DeadlineHost { ProbeDuration = TimeSpan.FromMilliseconds(40), SucceedOnProbe = 1 };
            var result = await Execute(host, "log text(waituntil(probe(), 20ms, 10ms))\n");
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 1 && host.Waits == 0,
                "a late successful predicate is not retried");
            Require(host.Messages.SequenceEqual(new[] { "false" }), "late success rejected");
        });
        await check("Zero timeout retains exactly one immediate probe", async () =>
        {
            var host = new DeadlineHost { SucceedOnProbe = 1 };
            var result = await Execute(host, "log text(waituntil(probe(), 0ms))\n");
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 1 && host.Waits == 0,
                "zero timeout retains immediate evaluation");
            Require(host.Messages.SequenceEqual(new[] { "true" }), "zero-time success preserved");
        });
        await check("Wait interval is clamped and never overrun by requested duration", async () =>
        {
            var host = new DeadlineHost();
            var result = await Execute(host, "log text(waituntil(probe(), 15ms, 100ms))\n");
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 1 && host.Waits == 1,
                "no callback after clamped wait");
            Require(host.RequestedWait == TimeSpan.FromMilliseconds(15), "host sees remaining time only");
        });
        await check("Expired deadline does not spend an extra provider operation", async () =>
        {
            var host = new DeadlineHost();
            var result = await Execute(host, "log text(waituntil(probe(), 10ms, 10ms))\n",
                maxHostOperations: 3);
            Require(result.Status == MacroRunStatus.Completed && host.Probes == 1 && host.Waits == 1,
                "predicate, one wait and log fit the exact three-operation budget");
            Require(host.Messages.SequenceEqual(new[] { "false" }), "log still occurs within budget");
        });
        await check("Cancellation during a host wait takes priority over expiration", async () =>
        {
            using var cancelled = new CancellationTokenSource();
            var host = new DeadlineHost { CancelOnWait = cancelled, WaitOverrun = TimeSpan.FromSeconds(1) };
            var result = await Execute(host, "log text(waituntil(probe(), 10ms, 10ms))\n",
                cancellationToken: cancelled.Token);
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED",
                "cooperative cancellation remains distinct from timeout");
            Require(host.Probes == 1 && host.Waits == 1 && host.Messages.Count == 0 && host.Cleanups == 1,
                "no post-cancellation provider or logging callback; cleanup executes");
        });
    }

    private static async Task<MacroRunResult> Execute(DeadlineHost host, string source,
        int maxHostOperations = ExecutionResourceBudgetDefaultOperations,
        CancellationToken cancellationToken = default)
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("deadline.test", "1", "probe", "probe",
            CommandKind.Function, 0, 0, "", (args, token) =>
            {
                token.ThrowIfCancellationRequested();
                host.Probes++;
                host.Time += host.ProbeDuration;
                return Task.FromResult(MacroValue.From(host.Probes == host.SucceedOnProbe));
            }, resultKind: MacroValueKind.Bool));
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null, "compile mocked predicate");
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            maxHostOperations: maxHostOperations, cancellationToken: cancellationToken);
    }

    private const int ExecutionResourceBudgetDefaultOperations = 10000;
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private sealed class DeadlineHost : IExecutionHost, IExecutionCleanup, IMonotonicClock
    {
        public TimeSpan Time { get; set; }
        public TimeSpan ProbeDuration { get; set; }
        public TimeSpan WaitOverrun { get; set; }
        public TimeSpan RequestedWait { get; private set; }
        public CancellationTokenSource? CancelOnWait { get; set; }
        public int SucceedOnProbe { get; set; } = -1;
        public int Probes { get; set; }
        public int Waits { get; private set; }
        public int Cleanups { get; private set; }
        public List<string> Messages { get; } = new();
        public TimeSpan MonotonicTime => Time;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();

        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            Waits++;
            RequestedWait += duration;
            Time += duration + WaitOverrun;
            CancelOnWait?.Cancel();
            return Task.CompletedTask;
        }

        public Task LogAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }

        public Task CleanupAsync(CancellationToken cancellationToken)
        {
            Cleanups++;
            return Task.CompletedTask;
        }
    }
}
