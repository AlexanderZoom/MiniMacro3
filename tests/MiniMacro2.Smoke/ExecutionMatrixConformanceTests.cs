using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>End-to-end EXE-01..05 and EXE-08..12, including unsafe-host negatives.</summary>
internal static class ExecutionMatrixConformanceTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("EXE-01 automation commands execute in exact recorded order", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var program = Compile("key \"F1\"\nmove 7, 8\nclick 7, 8\ntype \"hello\"\nlog \"done\"\n", registry);
            var run = await new MacroRuntime().RunAsync(program, registry, host);
            Require(run.Status == MacroRunStatus.Completed, "automation execution");
            Require(host.Trace.SequenceEqual(new[] { "KEY:F1", "MOVE:7,8", "CLICK:7,8", "TYPE:hello", "LOG:done" }),
                "all effects ordered once");
        });
        await check("EXE-02 nested procedure return resumes caller exactly once", async () =>
        {
            const string script = "log 'root-before'\nrun Outer()\nlog 'root-after'\n" +
                "proc Outer() { log 'outer-before'\nrun Inner()\nlog 'outer-after' }\n" +
                "proc Inner() { log 'inner' }\n";
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(Compile(script, registry), registry, host);
            Require(run.Status == MacroRunStatus.Completed, "nested run");
            Require(host.Trace.SequenceEqual(new[] { "LOG:root-before", "LOG:outer-before", "LOG:inner",
                "LOG:outer-after", "LOG:root-after" }), "caller resumes without duplicate frames");
        });
        await check("EXE-03 explicit named entry never auto-launches Main", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("macro Main { log 'named' }\nlog 'script'\n", registry);
            var scriptHost = new RecordingHost();
            var script = await new MacroRuntime().RunAsync(program, registry, scriptHost);
            Require(script.Status == MacroRunStatus.Completed &&
                scriptHost.Trace.SequenceEqual(new[] { "LOG:script" }), "implicit script only");
            var namedHost = new RecordingHost();
            var named = await new MacroRuntime().RunAsync(program, registry, namedHost, entryName: "Main");
            Require(named.Status == MacroRunStatus.Completed &&
                namedHost.Trace.SequenceEqual(new[] { "LOG:named" }), "explicit named entry only");
        });
        await check("EXE-04 identical seed and fake host clock reproduce entire action trace", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log text(random(1, 100))\nwait 11ms\nlog text(random(1, 100))\n", registry);
            var a = new RecordingHost();
            var b = new RecordingHost();
            var first = await new MacroRuntime().RunAsync(program, registry, a, randomSeed: 422);
            var second = await new MacroRuntime().RunAsync(program, registry, b, randomSeed: 422);
            Require(first.Status == MacroRunStatus.Completed && second.Status == MacroRunStatus.Completed,
                "both replays succeed");
            Require(a.Trace.Count == 2 && a.Trace.SequenceEqual(b.Trace) &&
                a.WaitCount == 1 && b.WaitCount == 1 && a.Elapsed == TimeSpan.FromMilliseconds(11) &&
                b.Elapsed == a.Elapsed, "deterministic RNG and virtual time");
        });
        await check("EXE-05 nested provider cancellation prevents effects and delays unload", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            using var cancellation = new CancellationTokenSource();
            bool unloadRefused = false;
            int callbacks = 0;
            registry.Register(new CommandDescriptor("exe.cancellation", "1", "stop", "stop_now",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    callbacks++;
                    try { registry.RemoveProvider("exe.cancellation"); }
                    catch (InvalidOperationException) { unloadRefused = true; }
                    cancellation.Cancel();
                    return Task.FromResult(MacroValue.Unit);
                }));
            var program = Compile("keydown 'Ctrl'\nrun Nested()\nlog 'never'\n" +
                "proc Nested() { stop_now\nlog 'also-never' }\n", registry);
            var run = await new MacroRuntime().RunAsync(program, registry, host, cancellationToken: cancellation.Token);
            Require(run.Status == MacroRunStatus.Cancelled && unloadRefused && callbacks == 1,
                "cancellation outranks callback success and unload is deferred");
            Require(host.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl" }) &&
                host.HeldKeys.Count == 0, "cleanup and no later effects");
            registry.RemoveProvider("exe.cancellation");
            var invalidated = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
            Require(invalidated.Status == MacroRunStatus.CatalogMismatch && callbacks == 1,
                "unloaded callback never runs again");
        });
        await check("EXE-08 step, host, wait and memory limits never allow later effects", async () =>
        {
            var registry = new CommandRegistry();
            var endlessHost = new RecordingHost();
            var steps = await new MacroRuntime().RunAsync(Compile("while true { local x = 1 }\nlog 'bad'\n", registry),
                registry, endlessHost, stepLimit: 30);
            Require(steps.Status == MacroRunStatus.BudgetExceeded && steps.ErrorCode == "MM2-E-BUDGET" &&
                endlessHost.Trace.Count == 0, "step limit");
            var host = new RecordingHost();
            var operations = await new MacroRuntime().RunAsync(Compile("log 'one'\nlog 'two'\n", registry),
                registry, host, maxHostOperations: 1);
            Require(operations.Status == MacroRunStatus.BudgetExceeded &&
                operations.ErrorCode == "MM2-E-HOST-BUDGET" && host.Trace.SequenceEqual(new[] { "LOG:one" }),
                "host operation limit");
            var waitHost = new RecordingHost();
            var waited = await new MacroRuntime().RunAsync(Compile("wait 50ms\nlog 'bad'\n", registry),
                registry, waitHost, maxRequestedWait: TimeSpan.FromMilliseconds(10));
            Require(waited.Status == MacroRunStatus.BudgetExceeded && waitHost.WaitCount == 0 &&
                waitHost.Trace.Count == 0, "wait admission budget");
            var stringHost = new RecordingHost();
            var bytes = await new MacroRuntime().RunAsync(Compile("local x = 'éé'\nlog 'bad'\n", registry),
                registry, stringHost, maxStringBytes: 3);
            Require(bytes.Status == MacroRunStatus.BudgetExceeded && bytes.ErrorCode == "MM2-E-STRING-BUDGET" &&
                stringHost.Trace.Count == 0, "UTF-8 memory bytes");
            var liveHost = new RecordingHost();
            var live = await new MacroRuntime().RunAsync(Compile("local a = 1\nlocal b = 2\nlog 'bad'\n", registry),
                registry, liveHost, maxLiveBindings: 1);
            Require(live.Status == MacroRunStatus.BudgetExceeded && live.ErrorCode == "MM2-E-MEMORY-BUDGET" &&
                liveHost.Trace.Count == 0, "live binding budget");
            var slow = new PausingHost();
            var timed = await new MacroRuntime().RunAsync(Compile("wait 1ms\nlog 'bad'\n", registry),
                registry, slow, maxDuration: TimeSpan.FromMilliseconds(80));
            Require(timed.Status == MacroRunStatus.BudgetExceeded && timed.ErrorCode == "MM2-E-TIME-BUDGET" &&
                slow.Trace.Count == 0, "cooperative wall-clock deadline");
            var depthHost = new RecordingHost();
            var depth = await new MacroRuntime().RunAsync(Compile(
                "proc Recurse(n) { if n <= 0 { return 0 } else { return Recurse(n-1) } }\n" +
                "log text(Recurse(65))\n", registry), registry, depthHost);
            Require(depth.Status == MacroRunStatus.Faulted && depth.ErrorCode == "MM2-E-DEPTH" &&
                depth.CallStack.Count > 0 && depthHost.Trace.Count == 0, "recursion limit");
        });
        await check("EXE-09 nested provider exception redacts message with identity, span and stack", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("exe.fail", "1", "boom", "fail_now",
                CommandKind.Action, 0, 0, "", (args, token) =>
                    throw new InvalidOperationException("PRIVATE_TOKEN_DO_NOT_ECHO")));
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(Compile("run Nested()\nlog 'bad'\n" +
                "proc Nested() { fail_now }\n", registry), registry, host);
            Require(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-HOST" &&
                run.ProviderId == "exe.fail" && run.CommandId == "boom" && run.Span?.Line == 3 &&
                run.CallStack.Count > 0, "structured fault and nested call chain");
            Require(!run.ErrorMessage.Contains("PRIVATE_TOKEN") && host.Trace.Count == 0,
                "sensitive host exception never surfaced or swallowed");
        });
        await check("EXE-10 correlation, source location and opt-in trace never expose secrets", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log 'PRIVATE_123'\nwait 5ms\n", registry);
            var one = await new MacroRuntime().RunAsync(program, registry, new RecordingHost(), captureTrace: true);
            var two = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
            Require(one.Status == MacroRunStatus.Completed && two.Status == MacroRunStatus.Completed &&
                one.RunId != Guid.Empty && one.RunId != two.RunId && two.Trace.Count == 0,
                "unique per-attempt identity and tracing disabled by default");
            Require(one.Trace.Any(e => e.Kind == "LogAttempt" && e.Span?.Line == 1) &&
                one.Trace.Any(e => e.Kind == "WaitAttempt" && e.Span?.Line == 2) &&
                one.Trace.All(e => !e.Kind.Contains("PRIVATE_123")) &&
                one.Usage.HostOperations == 2, "safe bounded located trace and usage");
        });
        await check("EXE-11 concurrent immutable program isolates locals and denies mid-run catalog swap", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("exe.concurrent", "1", "ping", "ping",
                CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            var program = Compile("local x = 0\nwait 1ms\nx = x + 1\nping\nlog text(x)\n", registry);
            var a = new PausingHost();
            var b = new PausingHost();
            var runtime = new MacroRuntime();
            var first = runtime.RunAsync(program, registry, a);
            var second = runtime.RunAsync(program, registry, b);
            await Task.WhenAll(a.Entered.Task, b.Entered.Task).WaitAsync(TimeSpan.FromSeconds(5));
            bool blocked = false;
            try { registry.RemoveProvider("exe.concurrent"); }
            catch (InvalidOperationException) { blocked = true; }
            a.Release.TrySetResult(true);
            b.Release.TrySetResult(true);
            var completed = await Task.WhenAll(first, second);
            Require(blocked && completed.All(x => x.Status == MacroRunStatus.Completed) &&
                a.Trace.SequenceEqual(new[] { "LOG:1" }) && b.Trace.SequenceEqual(new[] { "LOG:1" }),
                "immutable bindings and independent locals during concurrent runs");
            registry.RemoveProvider("exe.concurrent");
            var stale = await runtime.RunAsync(program, registry, new RecordingHost());
            Require(stale.Status == MacroRunStatus.CatalogMismatch, "compiled snapshot invalid after unload");
        });
        await check("EXE-12 held keys release on cancellation and provider fault", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            registry.Register(new CommandDescriptor("exe.cleanup", "1", "fail", "fail_after_down",
                CommandKind.Action, 0, 0, "", (args, token) =>
                    throw new InvalidOperationException("PRIVATE_KEY")));
            var script = Compile("keydown 'Ctrl'\nfail_after_down\nlog 'bad'\n", registry);
            var failed = await new MacroRuntime().RunAsync(script, registry, host);
            Require(failed.Status == MacroRunStatus.Faulted && host.HeldKeys.Count == 0 &&
                host.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl" }),
                "key release attempted and later log denied after fault");
            var waitHost = new RecordingHost();
            var secondRegistry = new CommandRegistry();
            AutomationProvider.Register(secondRegistry, waitHost);
            using var cts = new CancellationTokenSource();
            waitHost.CancelSource = cts;
            waitHost.CancelDuringWait = true;
            var cancelled = await new MacroRuntime().RunAsync(
                Compile("keydown 'Shift'\nwait 1ms\nlog 'bad'\n", secondRegistry),
                secondRegistry, waitHost, cancellationToken: cts.Token);
            Require(cancelled.Status == MacroRunStatus.Cancelled && waitHost.HeldKeys.Count == 0 &&
                waitHost.Trace.SequenceEqual(new[] { "KEYDOWN:Shift", "KEYUP:Shift" }),
                "cancellation cleanup and no post-cancel effects");
        });
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success && result.Program != null,
            "compile: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    private static void Require(bool condition, string explanation)
    {
        if (!condition) throw new InvalidOperationException(explanation);
    }

    private sealed class PausingHost : IExecutionHost
    {
        internal TaskCompletionSource<bool> Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> Trace { get; } = new();
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan delay, CancellationToken token)
        {
            Entered.TrySetResult(true);
            return Release.Task.WaitAsync(token);
        }
        public Task LogAsync(string text, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Trace.Add("LOG:" + text);
            return Task.CompletedTask;
        }
    }
}
