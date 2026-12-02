using System.Collections.Generic;
using System.Threading;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RuntimeInterruptionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Preflight stops before second host capability query after cancellation", async () =>
        {
            using var source = new CancellationTokenSource();
            var host = new InterruptingHost(source, cancelOnCapabilityRead: true);
            var registry = TwoCapabilities();
            var result = await new MacroRuntime().RunAsync(Compile("first_cap\nsecond_cap\n", registry),
                registry, host, cancellationToken: source.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel status");
            Assert(host.CapabilityQueries == 1 && host.LogCalls == 0, "no second query/effects");
        });
        await check("Preflight stops before second query after wall-clock deadline", async () =>
        {
            var host = new InterruptingHost(null, delayCapabilityRead: true);
            var registry = TwoCapabilities();
            var result = await new MacroRuntime().RunAsync(Compile("first_cap\nsecond_cap\n", registry),
                registry, host, maxDuration: TimeSpan.FromMilliseconds(20));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET", "deadline");
            Assert(host.CapabilityQueries == 1 && host.LogCalls == 0, "no second query/effects");
        });
        await check("Cancellation during successful cleanup is reported as Cancelled", async () =>
        {
            using var source = new CancellationTokenSource();
            var host = new InterruptingHost(source, cancelOnCleanup: true);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"done\"\n", registry),
                registry, host, cancellationToken: source.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel wins");
            Assert(host.CleanupCalls == 1 && host.LogCalls == 1, "cleanup after effects");
        });
        await check("Deadline during cleanup is reported as BudgetExceeded", async () =>
        {
            var host = new InterruptingHost(null, delayCleanup: true);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"done\"\n", registry),
                registry, host, maxDuration: TimeSpan.FromMilliseconds(20));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET", "cleanup deadline");
            Assert(host.CleanupCalls == 1 && host.LogCalls == 1, "cleanup attempted");
        });
        await check("Failed cleanup reports safety fault even if cancellation occurs", async () =>
        {
            using var source = new CancellationTokenSource();
            var host = new InterruptingHost(source, cancelOnCleanup: true, failCleanup: true);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"done\"\n", registry),
                registry, host, cancellationToken: source.Token);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLEANUP", "cleanup failure");
            Assert(!result.ErrorMessage.Contains("private"), "no host secrets");
        });
        await check("Cancellation outranks a simultaneous host clock fault", async () =>
        {
            using var source = new CancellationTokenSource();
            var host = new InterruptingHost(source, cancelOnClockRead: true);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"bad\"\n", registry),
                registry, host, cancellationToken: source.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel precedence");
            Assert(host.LogCalls == 0 && host.CleanupCalls == 1, "no logging after clock fault");
        });
        await check("Deadline outranks a simultaneous host clock fault", async () =>
        {
            var host = new InterruptingHost(null, delayClockRead: true);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"bad\"\n", registry),
                registry, host, maxDuration: TimeSpan.FromMilliseconds(20));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET", "deadline precedence");
            Assert(host.LogCalls == 0 && host.CleanupCalls == 1, "no logging after clock fault");
        });
        await check("Normal cleanup preserves Completed", async () =>
        {
            var host = new InterruptingHost(null);
            var registry = new CommandRegistry();
            var result = await new MacroRuntime().RunAsync(Compile("log \"ok\"\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.Completed && host.CleanupCalls == 1 && host.LogCalls == 1,
                "successful cleanup");
        });
    }

    private static CommandRegistry TwoCapabilities()
    {
        var registry = new CommandRegistry();
        registry.RegisterProvider(new[]
        {
            new CommandDescriptor("test", "1", "first", "first_cap", CommandKind.Action,
                0, 0, "first", (args, token) => Task.FromResult(MacroValue.Unit)),
            new CommandDescriptor("test", "1", "second", "second_cap", CommandKind.Action,
                0, 0, "second", (args, token) => Task.FromResult(MacroValue.Unit))
        });
        return registry;
    }
    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class InterruptingHost : IExecutionHost, IExecutionCleanup, IMonotonicClock
{
    private readonly CancellationTokenSource? _source;
    private readonly bool _cancelOnCapabilityRead;
    private readonly bool _delayCapabilityRead;
    private readonly bool _cancelOnCleanup;
    private readonly bool _delayCleanup;
    private readonly bool _failCleanup;
    private readonly bool _cancelOnClockRead;
    private readonly bool _delayClockRead;
    private static readonly IReadOnlyCollection<string> AllCapabilities = new[] { "first", "second" };
    internal InterruptingHost(CancellationTokenSource? source, bool cancelOnCapabilityRead = false,
        bool delayCapabilityRead = false, bool cancelOnCleanup = false, bool delayCleanup = false,
        bool failCleanup = false, bool cancelOnClockRead = false, bool delayClockRead = false)
    {
        _source = source;
        _cancelOnCapabilityRead = cancelOnCapabilityRead;
        _delayCapabilityRead = delayCapabilityRead;
        _cancelOnCleanup = cancelOnCleanup;
        _delayCleanup = delayCleanup;
        _failCleanup = failCleanup;
        _cancelOnClockRead = cancelOnClockRead;
        _delayClockRead = delayClockRead;
    }
    internal int CapabilityQueries { get; private set; }
    internal int CleanupCalls { get; private set; }
    internal int LogCalls { get; private set; }
    public IReadOnlyCollection<string> Capabilities
    {
        get
        {
            CapabilityQueries++;
            if (_cancelOnCapabilityRead) _source!.Cancel();
            if (_delayCapabilityRead) Thread.Sleep(100);
            return AllCapabilities;
        }
    }
    public TimeSpan MonotonicTime
    {
        get
        {
            if (_cancelOnClockRead) { _source!.Cancel(); throw new InvalidOperationException("private clock fault"); }
            if (_delayClockRead) { Thread.Sleep(100); throw new InvalidOperationException("private clock fault"); }
            return TimeSpan.Zero;
        }
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) { LogCalls++; return Task.CompletedTask; }
    public async Task CleanupAsync(CancellationToken token)
    {
        CleanupCalls++;
        if (_cancelOnCleanup) _source!.Cancel();
        if (_delayCleanup) await Task.Delay(100).ConfigureAwait(false);
        if (_failCleanup) throw new InvalidOperationException("private cleanup fault");
    }
}
