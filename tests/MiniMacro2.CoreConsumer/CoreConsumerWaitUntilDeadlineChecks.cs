using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public API deadline behavior without an Automation or FastFingers reference.</summary>
internal static class CoreConsumerWaitUntilDeadlineChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var host = new ConsumerDeadlineHost();
        int probes = 0;
        registry.Register(new CommandDescriptor("consumer.timer", "1", "ready", "consumer_ready",
            CommandKind.Function, 0, 0, "", (arguments, token) =>
            {
                token.ThrowIfCancellationRequested();
                probes++;
                return Task.FromResult(MacroValue.From(false));
            }, resultKind: MacroValueKind.Bool));
        var compiled = new MacroCompiler().Compile(
            "log text(waituntil(consumer_ready(), 25ms, 10ms))\n", registry);
        Require(compiled.Success && compiled.Program != null, "Core consumer predicate compiles");
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            maxHostOperations: 3);
        Require(result.Status == MacroRunStatus.Completed, "Core-only deadline run succeeds");
        Require(probes == 1 && host.WaitCalls == 1 && host.Messages.SequenceEqual(new[] { "false" }),
            "Core-only host overrun cannot cause a second callback or consume an extra operation");
        Require(host.CleanupCalls == 1, "Core-only cleanup occurs after deadline");

        var zero = new MacroCompiler().Compile(
            "log text(waituntil(consumer_ready(), 0ms))\n", registry);
        Require(zero.Success && zero.Program != null, "Core-only zero timeout compiles");
        result = await new MacroRuntime().RunAsync(zero.Program!, registry, host);
        Require(result.Status == MacroRunStatus.Completed && probes == 2 && host.WaitCalls == 1,
            "Core-only zero timeout still evaluates the initial predicate exactly once");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ConsumerDeadlineHost : IExecutionHost, IMonotonicClock, IExecutionCleanup
    {
        private TimeSpan _now;
        public int WaitCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public List<string> Messages { get; } = new();
        public TimeSpan MonotonicTime => _now;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            WaitCalls++;
            _now += duration + TimeSpan.FromMilliseconds(100);
            return Task.CompletedTask;
        }
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Messages.Add(message);
            return Task.CompletedTask;
        }
        public Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            return Task.CompletedTask;
        }
    }
}
