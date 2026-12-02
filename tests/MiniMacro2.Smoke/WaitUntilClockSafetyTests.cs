using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class WaitUntilClockSafetyTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Frozen virtual clock cannot spin forever in waituntil", async () =>
        {
            var host = new FrozenClockHost();
            var result = await Run("if waituntil(false, 10s, 10ms) {\nlog \"never\"\n}\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLOCK-STALLED",
                "stable clock-stall fault");
            Assert(host.Waits <= 256 && host.Waits > 0, "bounded polling");
            Assert(host.Logs == 0 && host.Cleanups == 1, "no side effects and cleanup attempted");
        });
        await check("Waituntil honors tighter step budget before stall threshold", async () =>
        {
            var host = new FrozenClockHost();
            var result = await Run("log text(waituntil(false, 10s, 10ms))\n", host, stepLimit: 25);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-BUDGET",
                "step budget takes precedence");
            Assert(host.Waits < 25 && host.Logs == 0, "no output after budget");
        });
        await check("Cancellation during stalled polling outranks clock failure", async () =>
        {
            using var source = new CancellationTokenSource();
            var host = new FrozenClockHost(source, cancelAfterWaits: 3);
            var result = await Run("log text(waituntil(false, 10s, 10ms))\n", host,
                cancellationToken: source.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED",
                "cancellation first");
            Assert(host.Waits == 3 && host.Logs == 0 && host.Cleanups == 1, "stop and cleanup");
        });
        await check("Predicate advancing virtual clock avoids false stall", async () =>
        {
            var host = new FrozenClockHost();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("clock", "1", "tick", "tick", CommandKind.Function,
                0, 0, "", (a, t) =>
                {
                    host.Advance(TimeSpan.FromMilliseconds(10));
                    return Task.FromResult(MacroValue.From(false));
                }, resultKind: MacroValueKind.Bool));
            var compiled = new MacroCompiler().Compile("log text(waituntil(tick(), 100ms, 10ms))\n", registry);
            Assert(compiled.Success, "compile predicate");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.Waits == 9 && host.Logs == 1,
                "predicate clock progress is valid");
        });
        await check("Zero timeout still evaluates once with frozen clock", async () =>
        {
            var host = new FrozenClockHost();
            var result = await Run("log text(waituntil(false, 0ms))\n", host);
            Assert(result.Status == MacroRunStatus.Completed && host.Waits == 0 && host.Logs == 1,
                "no polling for zero timeout");
        });
    }

    private static async Task<MacroRunResult> Run(string source, FrozenClockHost host, int stepLimit = 100000,
        CancellationToken cancellationToken = default)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            stepLimit: stepLimit, cancellationToken: cancellationToken);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class FrozenClockHost : IExecutionHost, IExecutionCleanup, IMonotonicClock
{
    private readonly CancellationTokenSource? _source;
    private readonly int _cancelAfterWaits;
    private TimeSpan _time;

    internal FrozenClockHost(CancellationTokenSource? source = null, int cancelAfterWaits = 0)
    {
        _source = source;
        _cancelAfterWaits = cancelAfterWaits;
    }

    public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
    public TimeSpan MonotonicTime => _time;
    internal int Waits { get; private set; }
    internal int Logs { get; private set; }
    internal int Cleanups { get; private set; }
    internal void Advance(TimeSpan duration) => _time += duration;

    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        Waits++;
        if (_cancelAfterWaits != 0 && Waits == _cancelAfterWaits) _source!.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task LogAsync(string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Logs++;
        return Task.CompletedTask;
    }

    public Task CleanupAsync(CancellationToken cancellationToken)
    {
        Cleanups++;
        return Task.CompletedTask;
    }
}
