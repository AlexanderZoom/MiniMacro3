using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ExecutionTelemetryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Telemetry disabled by default but usage remains observable", async () =>
        {
            var (result, host) = await Run("log \"hello\"\n");
            Require(result.Status == MacroRunStatus.Completed && result.RunId != Guid.Empty, "completed");
            Require(result.Trace.Count == 0 && !result.TraceTruncated, "opt-in only");
            Require(result.Usage.HostOperations == 1 && result.Usage.Steps > 0
                && result.Usage.RequestedWait == TimeSpan.Zero, "counters without tracing");
            Require(host.Trace.SequenceEqual(new[] { "LOG:hello" }), "real effect");
        });
        await check("Trace includes bounded ordered effects without values", async () =>
        {
            var (result, _) = await Run("log \"PRIVATE_987\"\nwait 10ms\n", captureTrace: true);
            Require(result.Status == MacroRunStatus.Completed, "completed");
            Require(result.Trace.Select(e => e.Kind).SequenceEqual(new[] {
                "RunStart", "EntryStart", "LogAttempt", "LogCompleted",
                "WaitAttempt", "WaitCompleted", "RunCompleted" }), "ordered events");
            Require(result.Usage.HostOperations == 2
                && result.Usage.RequestedWait == TimeSpan.FromMilliseconds(10), "usage");
            Require(result.Trace.All(e => e.Span == null || e.Span.Line > 0), "source spans");
            Require(!result.Trace.Any(e => e.Kind.Contains("PRIVATE_987")), "no script values");
            var writable = (IList<MacroTraceEvent>)result.Trace;
            try { writable.Clear(); throw new InvalidOperationException("trace mutable"); }
            catch (NotSupportedException) { }
        });
        await check("Failed budget cannot invent a second host attempt", async () =>
        {
            var (result, host) = await Run("log \"one\"\nlog \"two\"\n",
                captureTrace: true, maxHostOperations: 1);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-HOST-BUDGET", "budget fault");
            Require(result.Usage.HostOperations == 1, "reserved count");
            Require(result.Trace.Count(e => e.Kind == "LogAttempt") == 1
                && result.Trace.Last().Kind == "RunStopped", "no phantom attempt");
            Require(host.Trace.SequenceEqual(new[] { "LOG:one" }), "no extra effect");
        });
        await check("Rejected wait leaves both resource counters at zero", async () =>
        {
            var (result, host) = await Run("wait 30ms\n", captureTrace: true,
                maxRequestedWait: TimeSpan.FromMilliseconds(10));
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-WAIT-BUDGET", "wait limit");
            Require(result.Usage.HostOperations == 0
                && result.Usage.RequestedWait == TimeSpan.Zero && host.WaitCount == 0, "no reservation");
            Require(!result.Trace.Any(e => e.Kind == "WaitAttempt"), "no attempt");
        });
        await check("Provider events use stable IDs and exclude arguments", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("sample.provider", "1", "safe", "safe_call",
                CommandKind.Function, 1, 1, "", (a, t) => Task.FromResult(MacroValue.From(true)),
                argumentTypes: new[] { MacroValueKind.String }, resultKind: MacroValueKind.Bool));
            var (result, _) = await Run("if safe_call(\"PRIVATE_987\") {\nlog \"yes\"\n}\n",
                registry, captureTrace: true);
            Require(result.Status == MacroRunStatus.Completed, "completed");
            Require(result.Trace.Any(e => e.Kind == "FunctionCompleted"
                && e.ProviderId == "sample.provider" && e.CommandId == "safe"), "identity");
            Require(result.Trace.All(e => !e.Kind.Contains("PRIVATE_987")), "no arguments");
            Require(result.Usage.HostOperations == 2, "function and log counted");
        });
        await check("Host exception message is never exposed by trace", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("p", "1", "boom", "boom",
                CommandKind.Action, 0, 0, "", (a, t) => throw new InvalidOperationException("PRIVATE_987")));
            var (result, _) = await Run("boom\n", registry, captureTrace: true);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "fault");
            Require(result.Usage.HostOperations == 1, "failed invocation counted");
            Require(result.Trace.Any(e => e.Kind == "ActionAttempt" && e.CommandId == "boom"), "attempt");
            Require(result.Trace.All(e => !e.Kind.Contains("PRIVATE_987")), "no exception payload");
        });
        await check("Cancellation during host wait keeps reserved usage and no completed event", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("wait 100ms\nlog \"bad\"\n", registry);
            Require(compiled.Success, "compile");
            using var cts = new CancellationTokenSource();
            var host = new RecordingHost { CancelDuringWait = true, CancelSource = cts };
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                cancellationToken: cts.Token, captureTrace: true);
            Require(result.Status == MacroRunStatus.Cancelled, "cancelled");
            Require(result.Usage.HostOperations == 1
                && result.Usage.RequestedWait == TimeSpan.FromMilliseconds(100), "reserved wait");
            Require(result.Trace.Any(e => e.Kind == "WaitAttempt")
                && !result.Trace.Any(e => e.Kind == "WaitCompleted")
                && result.Trace.Last().Kind == "RunStopped", "accurate cancellation trace");
            Require(host.Trace.Count == 0, "no later effects");
        });
        await check("Polling usage counts exact successful host waits", async () =>
        {
            var (result, host) = await Run("log text(waituntil(false, 100ms, 10ms))\n",
                captureTrace: true, maxHostOperations: 2);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-HOST-BUDGET", "host budget");
            Require(result.Usage.HostOperations == 2
                && result.Usage.RequestedWait == TimeSpan.FromMilliseconds(20), "exact reservations");
            Require(host.WaitCount == 2 && host.Trace.Count == 0, "no log effect");
            Require(result.Trace.Count(e => e.Kind == "WaitCompleted") == 2, "two successful waits");
        });
        await check("Preflight denial has no host usage or attempted effect", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("p", "1", "a", "need_access",
                CommandKind.Action, 0, 0, "missing-cap", (a, t) => Task.FromResult(MacroValue.Unit)));
            var (result, _) = await Run("need_access\n", registry, captureTrace: true);
            Require(result.Status == MacroRunStatus.CapabilityMissing, "denied");
            Require(result.Usage.HostOperations == 0 && result.Usage.Steps == 0, "no execution");
            Require(result.Trace.Select(e => e.Kind).SequenceEqual(new[] { "RunStart", "RunStopped" }),
                "preflight trace");
        });
        await check("Cancelled before start still has run correlation", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"bad\"\n", registry);
            Require(compiled.Success, "compile");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry,
                new RecordingHost(), cancellationToken: cts.Token, captureTrace: true);
            Require(result.Status == MacroRunStatus.Cancelled && result.RunId != Guid.Empty, "cancelled");
            Require(result.Trace.Select(e => e.Kind).SequenceEqual(new[] { "RunStart", "RunStopped" }),
                "cancelled trace");
            Require(result.Usage.HostOperations == 0, "no effect");
        });
        await check("Parallel sessions have separate immutable trace snapshots", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"ok\"\n", registry);
            Require(compiled.Success, "compile");
            var runtime = new MacroRuntime();
            var a = runtime.RunAsync(compiled.Program!, registry, new RecordingHost(), captureTrace: true);
            var b = runtime.RunAsync(compiled.Program!, registry, new RecordingHost(), captureTrace: true);
            var results = await Task.WhenAll(a, b);
            Require(results.All(r => r.Status == MacroRunStatus.Completed && r.Trace.Count == 5), "runs");
            Require(results[0].RunId != results[1].RunId && results.All(r => r.Usage.HostOperations == 1),
                "independent correlation and usage");
        });
        await check("Trace truncation is explicit without changing execution", async () =>
        {
            var source = string.Concat(Enumerable.Repeat("log \"ok\"\n", 160));
            var (result, host) = await Run(source, captureTrace: true);
            Require(result.Status == MacroRunStatus.Completed && host.Trace.Count == 160, "all effects");
            Require(result.Trace.Count == 256 && result.TraceTruncated, "bounded trace");
            Require(result.Usage.HostOperations == 160, "complete usage despite truncation");
        });
    }

    private static async Task<(MacroRunResult, RecordingHost)> Run(string source,
        CommandRegistry? registry = null, bool captureTrace = false, int maxHostOperations = 10_000,
        TimeSpan? maxRequestedWait = null)
    {
        registry ??= new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            captureTrace: captureTrace, maxHostOperations: maxHostOperations,
            maxRequestedWait: maxRequestedWait);
        return (result, host);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
