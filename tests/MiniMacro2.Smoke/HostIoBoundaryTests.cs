using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class HostIoBoundaryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host wait failure has safe code, source span and no later effects", async () =>
        {
            var host = new IoProbeHost { FailWait = true };
            var result = await Run("wait 20ms\nlog \"unreachable\"\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT", "wait code");
            Assert(result.Span?.Line == 1 && result.Span?.Column == 1, "wait location");
            Assert(!result.ErrorMessage.Contains("private"), "no host exception disclosure");
            Assert(host.WaitCalls == 1 && host.LogCalls == 0 && host.CleanupCalls == 1, "no later effect and cleanup");
        });
        await check("Host log failure has safe code, source span and cleanup", async () =>
        {
            var host = new IoProbeHost { FailLog = true };
            var result = await Run("log \"secret\"\nwait 10ms\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LOG", "log code");
            Assert(result.Span?.Line == 1 && result.Span?.Column == 1, "log location");
            Assert(!result.ErrorMessage.Contains("private") && !result.ErrorMessage.Contains("secret"), "no data disclosure");
            Assert(host.LogCalls == 1 && host.WaitCalls == 0 && host.CleanupCalls == 1, "no later effect and cleanup");
        });
        await check("Waituntil polling host failure retains predicate source location", async () =>
        {
            var host = new IoProbeHost { FailWait = true };
            var result = await Run("if waituntil(false, 100ms, 10ms) {\nlog \"unreachable\"\n}\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT", "poll fault");
            Assert(result.Span?.Line == 1 && host.WaitCalls == 1 && host.LogCalls == 0, "located and no effects");
        });
        await check("Nested procedure host IO error retains call stack", async () =>
        {
            var host = new IoProbeHost { FailLog = true };
            var result = await Run("run Outer()\nproc Outer() {\nrun Inner()\n}\nproc Inner() {\nlog \"private\"\n}\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LOG", "nested code");
            Assert(result.Span?.Line == 6 && result.CallStack.SequenceEqual(new[] { "Inner", "Outer" }), "nested trace");
        });
        await check("Cancellation from host wait outranks host failure", async () =>
        {
            using var cts = new CancellationTokenSource();
            var host = new IoProbeHost { FailWait = true, CancelWait = cts };
            var result = await Run("wait 10ms\nlog \"unreachable\"\n", host, cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel wins");
            Assert(host.LogCalls == 0 && host.CleanupCalls == 1, "no later effects");
        });
        await check("Cancellation from host log outranks host failure", async () =>
        {
            using var cts = new CancellationTokenSource();
            var host = new IoProbeHost { FailLog = true, CancelLog = cts };
            var result = await Run("log \"secret\"\nlog \"unreachable\"\n", host, cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && host.LogCalls == 1, "cancel wins and no second log");
        });
        await check("Asynchronous host wait failure is located and not retried", async () =>
        {
            var host = new IoProbeHost { AsyncFailWait = true };
            var result = await Run("wait 10ms\nlog \"unreachable\"\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT", "async wait fault");
            Assert(host.WaitCalls == 1 && host.LogCalls == 0, "no retry or later log");
        });
        await check("Asynchronous host log failure is located and not retried", async () =>
        {
            var host = new IoProbeHost { AsyncFailLog = true };
            var result = await Run("log \"secret\"\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-LOG", "async log fault");
            Assert(host.LogCalls == 1 && !result.ErrorMessage.Contains("private"), "safe no retry");
        });
        await check("Unrelated host cancellation exception is a host fault", async () =>
        {
            var host = new IoProbeHost { ThrowUnrelatedCancellation = true };
            var result = await Run("wait 10ms\n", host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-WAIT", "foreign cancellation");
        });
        await check("Null string cannot enter the public runtime value contract", () =>
        {
            try { MacroValue.From((string)null!); throw new InvalidOperationException("null accepted"); }
            catch (ArgumentNullException) { }
            return Task.CompletedTask;
        });
        await check("Successful wait and log retain exact order and cleanup", async () =>
        {
            var host = new IoProbeHost();
            var result = await Run("wait 10ms\nlog \"ready\"\n", host);
            Assert(result.Status == MacroRunStatus.Completed, "completed");
            Assert(host.Trace.SequenceEqual(new[] { "WAIT:10", "LOG:ready", "CLEANUP" }), "ordered effects");
        });
        await check("Successful waituntil shares the same host IO boundary", async () =>
        {
            var host = new IoProbeHost();
            var result = await Run("if waituntil(false, 25ms, 10ms) {\nlog \"unreachable\"\n}\nlog \"done\"\n", host);
            Assert(result.Status == MacroRunStatus.Completed, "completed");
            Assert(host.Trace.SequenceEqual(new[] { "WAIT:10", "WAIT:10", "WAIT:5", "LOG:done", "CLEANUP" }), "bounded polling");
        });
    }

    private static async Task<MacroRunResult> Run(string source, IoProbeHost host, CancellationToken token = default)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, string.Join(";", compiled.Diagnostics));
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host, cancellationToken: token);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class IoProbeHost : IExecutionHost, IExecutionCleanup, IMonotonicClock
    {
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public TimeSpan MonotonicTime { get; private set; }
        public List<string> Trace { get; } = new();
        public int WaitCalls { get; private set; }
        public int LogCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public bool FailWait { get; set; }
        public bool FailLog { get; set; }
        public bool AsyncFailWait { get; set; }
        public bool AsyncFailLog { get; set; }
        public bool ThrowUnrelatedCancellation { get; set; }
        public CancellationTokenSource? CancelWait { get; set; }
        public CancellationTokenSource? CancelLog { get; set; }

        public Task WaitAsync(TimeSpan duration, CancellationToken token)
        {
            WaitCalls++;
            CancelWait?.Cancel();
            if (ThrowUnrelatedCancellation) throw new OperationCanceledException("private host detail");
            if (FailWait) throw new InvalidOperationException("private host detail");
            if (AsyncFailWait) return Task.FromException(new InvalidOperationException("private async detail"));
            token.ThrowIfCancellationRequested();
            MonotonicTime += duration;
            Trace.Add("WAIT:" + duration.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Task.CompletedTask;
        }
        public Task LogAsync(string message, CancellationToken token)
        {
            LogCalls++;
            CancelLog?.Cancel();
            if (FailLog) throw new InvalidOperationException("private host detail: " + message);
            if (AsyncFailLog) return Task.FromException(new InvalidOperationException("private async detail"));
            token.ThrowIfCancellationRequested();
            Trace.Add("LOG:" + message);
            return Task.CompletedTask;
        }
        public Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            Trace.Add("CLEANUP");
            return Task.CompletedTask;
        }
    }
}
