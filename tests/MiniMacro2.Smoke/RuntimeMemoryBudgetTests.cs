using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RuntimeMemoryBudgetTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Live local binding limit stops before later effects", async () =>
        {
            var (result, host) = await Run("local a = 1\nlocal b = 2\nlog \"bad\"\n",
                maxLiveBindings: 1);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-MEMORY-BUDGET", "binding cap");
            Require(result.Usage.PeakLiveBindings == 1 && host.Trace.Count == 0, "no later effect");
        });
        await check("Live string byte sum is bounded across distinct locals", async () =>
        {
            var (result, host) = await Run("local a = \"abc\"\nlocal b = \"def\"\nlog \"bad\"\n",
                maxLiveStringBytes: 5);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-MEMORY-BUDGET", "aggregate cap");
            Require(result.Usage.PeakLiveStringBytes == 3 && host.Trace.Count == 0, "atomic rejection");
        });
        await check("Nested lexical scope releases its reservations", async () =>
        {
            var (result, host) = await Run(
                "if true {\nlocal a = \"abcd\"\n}\nif true {\nlocal b = \"abcd\"\n}\nlog \"ok\"\n",
                maxLiveStringBytes: 4, maxLiveBindings: 1);
            Require(result.Status == MacroRunStatus.Completed, "sequential scopes");
            Require(result.Usage.PeakLiveBindings == 1 && result.Usage.PeakLiveStringBytes == 4,
                "peak counts only live values");
            Require(host.Trace.SequenceEqual(new[] { "LOG:ok" }), "log after release");
        });
        await check("Reassignment releases old string bytes before charging new value", async () =>
        {
            var (result, host) = await Run(
                "local a = \"abcd\"\na = \"z\"\nlocal b = \"abc\"\nlog a + b\n",
                maxLiveStringBytes: 4);
            Require(result.Status == MacroRunStatus.Completed, "reassignment");
            Require(result.Usage.PeakLiveStringBytes == 4 && result.Usage.PeakLiveBindings == 2,
                "correct peak");
            Require(host.Trace.SequenceEqual(new[] { "LOG:zabc" }), "replacement value");
        });
        await check("Over-budget reassignment cannot emit a later log", async () =>
        {
            var (result, host) = await Run(
                "local a = \"ab\"\nlocal b = \"c\"\na = \"abcd\"\nlog \"bad\"\n",
                maxLiveStringBytes: 4);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-MEMORY-BUDGET", "assignment cap");
            Require(result.Usage.PeakLiveStringBytes == 3 && host.Trace.Count == 0, "old reservation retained");
        });
        await check("Shadowed parent local remains charged until parent exits", async () =>
        {
            var (result, host) = await Run(
                "local a = \"abc\"\nif true {\nlocal a = \"abc\"\n}\nlog \"bad\"\n",
                maxLiveStringBytes: 5);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-MEMORY-BUDGET", "shadow counted");
            Require(result.Usage.PeakLiveStringBytes == 3 && host.Trace.Count == 0, "no effect");
        });
        await check("Loop iteration frames release locals and count for-index", async () =>
        {
            var script = "for i in 1..3 {\nlocal x = \"abc\"\n}\nlog \"ok\"\n";
            var (ok, host) = await Run(script, maxLiveStringBytes: 3, maxLiveBindings: 2);
            Require(ok.Status == MacroRunStatus.Completed && ok.Usage.PeakLiveBindings == 2,
                "index and body local coexist");
            Require(ok.Usage.PeakLiveStringBytes == 3 && host.Trace.SequenceEqual(new[] { "LOG:ok" }),
                "frame released each iteration");
            var (blocked, deniedHost) = await Run(script, maxLiveStringBytes: 3, maxLiveBindings: 1);
            Require(blocked.Status == MacroRunStatus.BudgetExceeded
                && blocked.ErrorCode == "MM2-E-MEMORY-BUDGET" && deniedHost.Trace.Count == 0,
                "for index also counts");
        });
        await check("Procedure argument and body locals are live simultaneously", async () =>
        {
            var script = "run Work(\"abc\")\nlocal after = \"abc\"\nlog \"ok\"\n"
                + "proc Work(value) {\nlocal copy = value\n}\n";
            var (ok, host) = await Run(script, maxLiveStringBytes: 6, maxLiveBindings: 2);
            Require(ok.Status == MacroRunStatus.Completed && ok.Usage.PeakLiveStringBytes == 6,
                "argument and alias counted");
            Require(host.Trace.SequenceEqual(new[] { "LOG:ok" }), "proc frame released");
            var (blocked, deniedHost) = await Run(script, maxLiveStringBytes: 5);
            Require(blocked.Status == MacroRunStatus.BudgetExceeded
                && blocked.ErrorCode == "MM2-E-MEMORY-BUDGET" && deniedHost.Trace.Count == 0,
                "procedure body rejected");
        });
        await check("Public entry argument participates in live budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("macro Entry(message) {\nlog message\n}\n", registry);
            Require(compiled.Success, "compile entry");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                entryName: "Entry", entryArguments: new[] { MacroValue.From("abcd") },
                maxLiveStringBytes: 3);
            Require(result.Status == MacroRunStatus.BudgetExceeded
                && result.ErrorCode == "MM2-E-MEMORY-BUDGET" && host.Trace.Count == 0,
                "entry rejected before host log");
        });
        await check("Memory limits cannot be disabled or raised above defaults", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"ok\"\n", registry);
            Require(compiled.Success, "compile");
            var runtime = new MacroRuntime();
            await Reject(() => runtime.RunAsync(compiled.Program!, registry, new RecordingHost(),
                maxLiveBindings: 0));
            await Reject(() => runtime.RunAsync(compiled.Program!, registry, new RecordingHost(),
                maxLiveBindings: 4097));
            await Reject(() => runtime.RunAsync(compiled.Program!, registry, new RecordingHost(),
                maxLiveStringBytes: 0));
            await Reject(() => runtime.RunAsync(compiled.Program!, registry, new RecordingHost(),
                maxLiveStringBytes: 8_388_609));
        });
        await check("Parallel runs have independent live-memory accounting", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("local x = \"abcd\"\nlog x\n", registry);
            Require(compiled.Success, "compile");
            var hostA = new RecordingHost();
            var hostB = new RecordingHost();
            var runtime = new MacroRuntime();
            var results = await Task.WhenAll(
                runtime.RunAsync(compiled.Program!, registry, hostA, maxLiveStringBytes: 3),
                runtime.RunAsync(compiled.Program!, registry, hostB, maxLiveStringBytes: 4));
            Require(results[0].Status == MacroRunStatus.BudgetExceeded
                && results[1].Status == MacroRunStatus.Completed, "independent limits");
            Require(hostA.Trace.Count == 0 && hostB.Trace.SequenceEqual(new[] { "LOG:abcd" }),
                "only allowed run logs");
        });
    }

    private static async Task<(MacroRunResult, RecordingHost)> Run(string source,
        int maxLiveStringBytes = 8_388_608, int maxLiveBindings = 4096)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            maxLiveStringBytes: maxLiveStringBytes, maxLiveBindings: maxLiveBindings);
        return (result, host);
    }

    private static async Task Reject(Func<Task<MacroRunResult>> run)
    {
        try { await run(); throw new InvalidOperationException("Accepted invalid limit"); }
        catch (ArgumentOutOfRangeException) { }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
