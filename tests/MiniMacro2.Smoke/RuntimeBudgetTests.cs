using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RuntimeBudgetTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Time budget stops cooperative host wait", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("wait 15s\nlog \"bad\"\n", registry);
            var host = new BlockingWaitHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxDuration: TimeSpan.FromMilliseconds(100));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET", "deadline status");
            Assert(host.LogCount == 0, "no effects after timeout");
        });
        await check("User cancellation wins over later wall-clock deadline", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("wait 15s\nlog \"bad\"\n", registry);
            var host = new BlockingWaitHost();
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(TimeSpan.FromMilliseconds(40));
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token, maxDuration: TimeSpan.FromSeconds(2));
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "user cancel status");
            Assert(host.LogCount == 0, "no effects after cancel");
        });
        await check("Normal run completes within deadline", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"ok\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxDuration: TimeSpan.FromSeconds(2));
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:ok" }), "normal path");
        });
        await check("Time and step limits cannot be relaxed", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"ok\"\n", registry);
            var runtime = new MacroRuntime();
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(),
                maxDuration: TimeSpan.FromMinutes(11)));
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(),
                maxDuration: TimeSpan.Zero));
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(),
                stepLimit: 1_000_001));
        });
        await check("UTF-8 multi-byte string respects byte budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("local x = \"éé\"\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host, maxStringBytes: 3);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-STRING-BUDGET", "byte budget");
            Assert(host.Trace.Count == 0, "no later effects");
        });
        await check("Concatenation is rejected before creating oversized string", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("local x = \"abc\" + \"def\"\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host, maxStringBytes: 5);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-STRING-BUDGET", "concat gate");
            Assert(host.Trace.Count == 0, "no later effects");
        });
        await check("Provider string return obeys budget and identity", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("provider", "1", "oversize", "oversize",
                CommandKind.Function, 0, 0, "", (args, token) => Task.FromResult(MacroValue.From("abcdef")),
                resultKind: MacroValueKind.String));
            var compiled = Compile("local x = oversize()\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host, maxStringBytes: 5);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-STRING-BUDGET", "provider result cap");
            Assert(result.ProviderId == "provider" && result.CommandId == "oversize", "provider identity");
            Assert(host.Trace.Count == 0, "no later effects");
        });
        await check("Time budget still releases resources after cancellation", async () =>
        {
            var registry = new CommandRegistry();
            var host = new BudgetCleanupHost();
            registry.Register(new CommandDescriptor("provider", "1", "hold", "hold",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    host.Held = true;
                    return Task.FromResult(MacroValue.Unit);
                }, requiresCleanup: true));
            var compiled = Compile("hold\nwait 15s\nlog \"bad\"\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxDuration: TimeSpan.FromMilliseconds(100));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-TIME-BUDGET", "timeout");
            Assert(!host.Held && host.CleanupCount == 1 && host.LogCount == 0, "cleanup after budget");
        });
        await check("Null provider result becomes controlled fault", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("provider", "1", "null", "null_value",
                CommandKind.Function, 0, 0, "", (args, token) => Task.FromResult<MacroValue>(null!),
                resultKind: MacroValueKind.String));
            var compiled = Compile("local x = null_value()\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-RESULT", "null fault");
            Assert(result.ProviderId == "provider" && result.CommandId == "null", "fault identity");
            Assert(host.Trace.Count == 0, "no later effects");
        });
        await check("Log events limited per monotonic minute", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"one\"\nlog \"two\"\nlog \"three\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxLogEventsPerMinute: 2);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-LOG-BUDGET", "log cap");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:one", "LOG:two" }), "exact allowed effects");
        });
        await check("Log rate window expires at exact monotonic boundary", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            var compiled = Compile("log \"first\"\nwait 59999ms\nlog \"second\"\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxLogEventsPerMinute: 1);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-LOG-BUDGET",
                "one millisecond before boundary is still limited");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:first" }), "no second effect");

            var atBoundary = Compile("log \"first\"\nwait 60s\nlog \"second\"\n", registry);
            host = new RecordingHost();
            result = await new MacroRuntime().RunAsync(atBoundary, registry, host, maxLogEventsPerMinute: 1);
            Assert(result.Status == MacroRunStatus.Completed, "exact boundary releases quota");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:first", "LOG:second" }), "both effects at boundary");
        });
        await check("Log rate window is sliding rather than aligned to a minute", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            var compiled = Compile("log \"one\"\nwait 30s\nlog \"two\"\nwait 30s\nlog \"three\"\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host, maxLogEventsPerMinute: 2);
            Assert(result.Status == MacroRunStatus.Completed, "oldest event should expire at 60 seconds");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:one", "LOG:two", "LOG:three" }), "all three accepted");
        });
        await check("Backward monotonic clock is rejected before log effect", async () =>
        {
            var registry = new CommandRegistry();
            var host = new ReversingLogClockHost();
            var compiled = Compile("log \"one\"\nlog \"two\"\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host, maxLogEventsPerMinute: 2);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLOCK", "clock fault");
            Assert(host.LogCount == 1, "second log was never emitted");
        });
        await check("Near-maximum monotonic time does not overflow log window", async () =>
        {
            var registry = new CommandRegistry();
            var host = new NearMaximumLogClockHost();
            var compiled = Compile("log \"one\"\nlog \"two\"\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxLogEventsPerMinute: 1);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-LOG-BUDGET",
                "near-max clock must preserve the rate limit without overflow");
            Assert(host.LogCount == 1, "second effect blocked");
        });
        await check("String and log budgets cannot be relaxed", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"ok\"\n", registry);
            var runtime = new MacroRuntime();
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxStringBytes: 0));
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxStringBytes: 1_048_577));
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxLogEventsPerMinute: 0));
            await RejectArgument(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxLogEventsPerMinute: 1001));
        });
        await check("Compiler rejects source above four MiB", () =>
        {
            var registry = new CommandRegistry();
            var compiler = new MacroCompiler();
            var oversized = "#" + new string('x', 4 * 1024 * 1024);
            var result = compiler.Compile(oversized, registry);
            Assert(!result.Success && result.Diagnostics.Any(d => d.Code == "MM2-E-SOURCE-BUDGET"), "compile gate");
            return Task.CompletedTask;
        });
    }

    private static CompiledProgram Compile(string code, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(code, registry);
        Assert(compiled.Success, "invalid test script: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static async Task RejectArgument(Func<Task<MacroRunResult>> action)
    {
        try { await action(); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Invalid limit was accepted");
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}

internal sealed class BlockingWaitHost : IExecutionHost
{
    public int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public async Task WaitAsync(TimeSpan time, CancellationToken token)
        => await Task.Delay(Timeout.Infinite, token);
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
}

internal sealed class BudgetCleanupHost : IExecutionHost, IExecutionCleanup
{
    public bool Held { get; set; }
    public int CleanupCount { get; private set; }
    public int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public async Task WaitAsync(TimeSpan time, CancellationToken token)
        => await Task.Delay(Timeout.Infinite, token);
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
    public Task CleanupAsync(CancellationToken token)
    {
        CleanupCount++;
        Held = false;
        return Task.CompletedTask;
    }
}

internal sealed class ReversingLogClockHost : IExecutionHost, IMonotonicClock
{
    private int _reads;
    public int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public TimeSpan MonotonicTime => ++_reads == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(1);
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
}

internal sealed class NearMaximumLogClockHost : IExecutionHost, IMonotonicClock
{
    public int LogCount { get; private set; }
    public IReadOnlyCollection<string> Capabilities { get; } = Array.Empty<string>();
    public TimeSpan MonotonicTime => TimeSpan.MaxValue - TimeSpan.FromSeconds(1);
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token)
    {
        LogCount++;
        return Task.CompletedTask;
    }
}
