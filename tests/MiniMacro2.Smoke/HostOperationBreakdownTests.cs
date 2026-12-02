using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public, per-run reservation/completion accounting across all host boundaries.</summary>
internal static class HostOperationBreakdownTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Host usage breakdown covers action function wait and log", async () =>
        {
            int actions = 0;
            int functions = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("usage", "1", "act", "probe",
                CommandKind.Action, 0, 0, "", (a, t) =>
                {
                    actions++;
                    return Task.FromResult(MacroValue.Unit);
                }));
            registry.Register(new CommandDescriptor("usage", "1", "func", "ready",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    functions++;
                    return Task.FromResult(MacroValue.From(true));
                }, resultKind: MacroValueKind.Bool));
            var result = await Run("probe\nif ready() {\nwait 5ms\nlog 'ok'\n}\n", registry);
            Require(result.Status == MacroRunStatus.Completed && actions == 1 && functions == 1,
                "both provider kinds execute");
            AssertUsage(result, 4, 4, 1, 1, 1, 1);
            Require(result.Usage.RequestedWait == TimeSpan.FromMilliseconds(5), "wait duration");
            Require(result.Trace.Count == 0, "usage independent of trace opt-in");
        });
        await check("Failed action is reserved but not completed or retried", async () =>
        {
            int calls = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("usage", "1", "fail", "fail",
                CommandKind.Action, 0, 0, "", (a, t) =>
                {
                    calls++;
                    throw new InvalidOperationException("private callback payload");
                }));
            var result = await Run("fail\nlog 'never'\n", registry);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST"
                && !result.ErrorMessage.Contains("private") && calls == 1, "safe failure");
            AssertUsage(result, 1, 0, 1, 0, 0, 0);
        });
        await check("Wrong provider result never counts as completed", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("usage", "1", "wrong", "wrong",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From("wrong")),
                resultKind: MacroValueKind.Bool));
            var result = await Run("log text(wrong())\n", registry);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-RESULTTYPE",
                "contract fault");
            AssertUsage(result, 1, 0, 0, 1, 0, 0);
        });
        await check("Cancellation after wait reservation does not claim completion", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("wait 100ms\nlog 'never'\n", registry);
            using var cancel = new CancellationTokenSource();
            var host = new RecordingHost { CancelDuringWait = true, CancelSource = cancel };
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: cancel.Token);
            Require(result.Status == MacroRunStatus.Cancelled, "cooperative cancellation");
            AssertUsage(result, 1, 0, 0, 0, 1, 0);
        });
        await check("Rejected host budget never reserves phantom operation", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log 'first'\nlog 'second'\n", registry);
            var result = await new MacroRuntime().RunAsync(program, registry, new RecordingHost(),
                maxHostOperations: 1);
            Require(result.Status == MacroRunStatus.BudgetExceeded &&
                result.ErrorCode == "MM2-E-HOST-BUDGET", "budget fault");
            AssertUsage(result, 1, 1, 0, 0, 0, 1);
        });
        await check("Rejected wait duration leaves all operation counts at zero", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("wait 100ms\n", registry);
            var result = await new MacroRuntime().RunAsync(program, registry, new RecordingHost(),
                maxRequestedWait: TimeSpan.FromMilliseconds(5));
            Require(result.ErrorCode == "MM2-E-WAIT-BUDGET", "wait rejection");
            AssertUsage(result, 0, 0, 0, 0, 0, 0);
        });
        await check("Capability preflight has no host operation reservations", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("usage", "1", "protected", "protected",
                CommandKind.Action, 0, 0, "missing", (a, t) => Task.FromResult(MacroValue.Unit)));
            var result = await Run("protected\n", registry);
            Require(result.Status == MacroRunStatus.CapabilityMissing, "capability denial");
            AssertUsage(result, 0, 0, 0, 0, 0, 0);
        });
        await check("Parallel runs keep independent completion counters", async () =>
        {
            var registry = new CommandRegistry();
            var program = Compile("log 'one'\nlog 'two'\n", registry);
            var runtime = new MacroRuntime();
            var results = await Task.WhenAll(
                runtime.RunAsync(program, registry, new RecordingHost(), maxHostOperations: 1),
                runtime.RunAsync(program, registry, new RecordingHost(), maxHostOperations: 2));
            AssertUsage(results[0], 1, 1, 0, 0, 0, 1);
            AssertUsage(results[1], 2, 2, 0, 0, 0, 2);
            Require(results[0].Status == MacroRunStatus.BudgetExceeded &&
                results[1].Status == MacroRunStatus.Completed, "independent outcomes");
        });
    }

    private static async Task<MacroRunResult> Run(string source, CommandRegistry registry)
        => await new MacroRuntime().RunAsync(Compile(source, registry), registry, new RecordingHost());

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null,
            "test compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static void AssertUsage(MacroRunResult result, int attempts, int completed,
        int actions, int functions, int waits, int logs)
    {
        var usage = result.Usage;
        Require(usage.HostOperations == attempts && usage.CompletedHostOperations == completed,
            "attempt/completion counters");
        Require(usage.ActionAttempts == actions && usage.FunctionAttempts == functions &&
            usage.WaitAttempts == waits && usage.LogAttempts == logs, "operation breakdown");
        Require(actions + functions + waits + logs == attempts && completed <= attempts,
            "accounting invariants");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
