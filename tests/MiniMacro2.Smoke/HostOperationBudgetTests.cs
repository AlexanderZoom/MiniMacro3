using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class HostOperationBudgetTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("External operation cap stops log after exact allowance", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("log \"one\"\nlog \"two\"\nlog \"three\"\n", host,
                maxHostOperations: 2);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 3);
            Assert(host.Trace.SequenceEqual(new[] { "LOG:one", "LOG:two" }), "no third effect");
        });
        await check("Rejected log does not consume a second host operation", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("log \"one\"\nlog \"two\"\n", host,
                maxHostOperations: 1, maxLogEventsPerMinute: 1);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 2);
            Assert(host.Trace.SequenceEqual(new[] { "LOG:one" }), "only reserved effect emitted");
        });
        await check("Rate limit rejects log before host effect", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("log \"one\"\nlog \"two\"\n", host,
                maxHostOperations: 3, maxLogEventsPerMinute: 1);
            AssertBudget(result, "MM2-E-LOG-BUDGET", 2);
            Assert(host.Trace.SequenceEqual(new[] { "LOG:one" }), "rate limit suppresses host call");
        });
        await check("Rate limit does not count waits as logs", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("log \"one\"\nwait 1ms\nlog \"two\"\n", host,
                maxHostOperations: 3, maxLogEventsPerMinute: 1);
            AssertBudget(result, "MM2-E-LOG-BUDGET", 3);
            Assert(host.WaitCount == 1 && host.Trace.SequenceEqual(new[] { "LOG:one" }),
                "wait counts as operation but not log event");
        });
        await check("Wait and log consume same external operation allowance", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("wait 10ms\nlog \"done\"\nwait 1ms\n", host,
                maxHostOperations: 2);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 3);
            Assert(host.WaitCount == 1 && host.Trace.SequenceEqual(new[] { "LOG:done" }), "mixed cap");
        });
        await check("Plugin action shares allowance with built-in host effects", async () =>
        {
            int invocations = 0;
            var registry = WithAction(() => invocations++);
            var host = new RecordingHost();
            var result = await Run("log \"before\"\nprobe\nlog \"after\"\n", host,
                maxHostOperations: 1, registry: registry);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 2);
            Assert(result.ProviderId == "mock" && result.CommandId == "probe", "provider attribution");
            Assert(invocations == 0 && host.Trace.SequenceEqual(new[] { "LOG:before" }), "no callback");
        });
        await check("Plugin function is budgeted before its callback", async () =>
        {
            int calls = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "query", "query", CommandKind.Function,
                0, 0, "", (a, t) => { calls++; return Task.FromResult(MacroValue.From(true)); },
                resultKind: MacroValueKind.Bool));
            var host = new RecordingHost();
            var result = await Run("log \"before\"\nif query() {\nlog \"after\"\n}\n", host,
                maxHostOperations: 1, registry: registry);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 2);
            Assert(calls == 0 && host.Trace.SequenceEqual(new[] { "LOG:before" }), "function not invoked");
        });
        await check("External cap permits exactly N provider invocations", async () =>
        {
            int invocations = 0;
            var registry = WithAction(() => invocations++);
            var result = await Run("probe\nprobe\nprobe\n", new RecordingHost(),
                maxHostOperations: 2, registry: registry);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 3);
            Assert(invocations == 2, "exact provider allowance");
        });
        await check("Requested wait quota is cumulative and checked before host", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("wait 10ms\nwait 15ms\nwait 1ms\nlog \"bad\"\n", host,
                maxRequestedWait: TimeSpan.FromMilliseconds(25));
            AssertBudget(result, "MM2-E-WAIT-BUDGET", 3);
            Assert(host.WaitCount == 2 && host.Elapsed == TimeSpan.FromMilliseconds(25), "no extra wait");
            Assert(host.Trace.Count == 0, "no log after wait budget");
        });
        await check("Single oversized wait has no host effects", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("wait 100ms\nlog \"bad\"\n", host,
                maxRequestedWait: TimeSpan.FromMilliseconds(50));
            AssertBudget(result, "MM2-E-WAIT-BUDGET", 1);
            Assert(host.WaitCount == 0 && host.Trace.Count == 0, "rejected before host");
        });
        await check("Waituntil polling consumes host operations", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("if waituntil(false, 100ms, 10ms) {\nlog \"bad\"\n}\n", host,
                maxHostOperations: 2);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-HOST-BUDGET",
                "poll cap");
            Assert(host.WaitCount == 2 && host.Trace.Count == 0, "poll cap before third wait");
        });
        await check("Waituntil polling consumes cumulative requested waits", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("if waituntil(false, 100ms, 10ms) {\nlog \"bad\"\n}\n", host,
                maxRequestedWait: TimeSpan.FromMilliseconds(25));
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-WAIT-BUDGET",
                "poll duration cap");
            Assert(host.WaitCount == 2 && host.Elapsed == TimeSpan.FromMilliseconds(20), "no third wait");
        });
        await check("Immediately true predicate does not consume host operations", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("local ready = waituntil(true, 100ms)\nlog text(ready)\n", host,
                maxHostOperations: 1);
            Assert(result.Status == MacroRunStatus.Completed, "predicate without waits");
            Assert(host.WaitCount == 0 && host.Trace.SequenceEqual(new[] { "LOG:true" }), "only log consumed");
        });
        await check("Failed plugin invocation consumes its single allowance without retry", async () =>
        {
            int invocations = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "fail", "fail", CommandKind.Action,
                0, 0, "", (a, t) => { invocations++; throw new InvalidOperationException("secret"); }));
            var host = new RecordingHost();
            var result = await Run("fail\nlog \"bad\"\n", host, maxHostOperations: 1, registry: registry);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "provider fault");
            Assert(invocations == 1 && host.Trace.Count == 0, "no retry");
        });
        await check("Concurrent sessions have independent external quotas", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"first\"\nlog \"second\"\n", registry);
            var first = new RecordingHost();
            var second = new RecordingHost();
            var runtime = new MacroRuntime();
            var outcomes = await Task.WhenAll(
                runtime.RunAsync(compiled, registry, first, maxHostOperations: 1),
                runtime.RunAsync(compiled, registry, second, maxHostOperations: 2));
            Assert(outcomes[0].ErrorCode == "MM2-E-HOST-BUDGET", "first capped");
            Assert(outcomes[1].Status == MacroRunStatus.Completed, "second independent");
            Assert(first.Trace.Count == 1 && second.Trace.Count == 2, "isolated budgets");
        });
        await check("Host budget limits cannot be disabled or relaxed", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log \"ok\"\n", registry);
            var runtime = new MacroRuntime();
            await Reject(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxHostOperations: 0));
            await Reject(() => runtime.RunAsync(compiled, registry, new RecordingHost(), maxHostOperations: 10001));
            await Reject(() => runtime.RunAsync(compiled, registry, new RecordingHost(),
                maxRequestedWait: TimeSpan.Zero));
            await Reject(() => runtime.RunAsync(compiled, registry, new RecordingHost(),
                maxRequestedWait: TimeSpan.FromMinutes(11)));
        });
        await check("Host quota failure still releases a held keyboard key", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var result = await Run("keydown \"F1\"\nlog \"blocked\"\n", host,
                maxHostOperations: 1, registry: registry);
            AssertBudget(result, "MM2-E-HOST-BUDGET", 2);
            Assert(host.Trace.Contains("KEYDOWN:F1") && host.Trace.Contains("KEYUP:F1")
                && !host.Trace.Contains("LOG:blocked") && host.HeldKeys.Count == 0,
                "cleanup remains outside effect quota");
        });
        await check("Cancellation takes priority over exhausted host quota", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var registry = new CommandRegistry();
            int invocations = 0;
            registry.Register(new CommandDescriptor("mock", "1", "cancel", "cancel", CommandKind.Action,
                0, 0, "", (a, t) =>
                {
                    invocations++;
                    cancellation.Cancel();
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = Compile("cancel\nlog \"blocked\"\n", registry);
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cancellation.Token, maxHostOperations: 1);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED",
                "cancellation precedence");
            Assert(invocations == 1 && host.Trace.Count == 0, "no later effects");
        });
        await check("Default quotas preserve ordinary successful execution", async () =>
        {
            int calls = 0;
            var registry = WithAction(() => calls++);
            var host = new RecordingHost();
            var result = await Run("probe\nwait 1ms\nlog \"ok\"\n", host, registry: registry);
            Assert(result.Status == MacroRunStatus.Completed && calls == 1, "default success");
            Assert(host.WaitCount == 1 && host.Trace.SequenceEqual(new[] { "LOG:ok" }), "ordered host calls");
        });
    }

    private static async Task<MacroRunResult> Run(string source, RecordingHost host,
        int maxHostOperations = 10_000, TimeSpan? maxRequestedWait = null, CommandRegistry? registry = null,
        int maxLogEventsPerMinute = 1000)
    {
        registry ??= new CommandRegistry();
        var compiled = Compile(source, registry);
        return await new MacroRuntime().RunAsync(compiled, registry, host,
            maxHostOperations: maxHostOperations, maxRequestedWait: maxRequestedWait,
            maxLogEventsPerMinute: maxLogEventsPerMinute);
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "test source: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    private static CommandRegistry WithAction(Action callback)
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("mock", "1", "probe", "probe", CommandKind.Action,
            0, 0, "", (a, t) => { callback(); return Task.FromResult(MacroValue.Unit); }));
        return registry;
    }

    private static void AssertBudget(MacroRunResult result, string code, int line)
    {
        Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == code, "budget status: " + code);
        Assert(result.Span?.Line == line && result.RunId != Guid.Empty, "located and correlated budget fault");
    }

    private static async Task Reject(Func<Task<MacroRunResult>> action)
    {
        try { await action(); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new InvalidOperationException("Invalid quota was accepted");
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
