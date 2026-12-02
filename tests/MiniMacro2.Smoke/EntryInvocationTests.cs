using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class EntryInvocationTests
{
    private const string Source = "macro Greet(name, count = 2) {\nlog name\nlog text(count)\nreturn count\n}\n";

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Entry receives explicit values and returns a value", async () =>
        {
            var (result, host) = await Run(Source, "Greet", MacroValue.From("Ada"), MacroValue.From(3.0));
            Assert(result.Status == MacroRunStatus.Completed && result.Value.AsNumber() == 3, "entry result");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:Ada", "LOG:3" }), "argument order");
            Assert(result.RunId != Guid.Empty, "run correlation");
        });
        await check("Entry evaluates optional default with explicit first argument", async () =>
        {
            var (result, host) = await Run(Source, "Greet", MacroValue.From("Bob"));
            Assert(result.Status == MacroRunStatus.Completed && result.Value.AsNumber() == 2, "default");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:Bob", "LOG:2" }), "default trace");
        });
        await check("Entry accepts all-optional parameter defaults", async () =>
        {
            var (result, host) = await Run("macro Start(x = 7) {\nlog text(x)\n}\n", "Start");
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:7" }), "default entry");
        });
        await check("Entry uses same defaults and scoping as language calls", async () =>
        {
            var source = "macro Start(x, y = 3) {\nrun Inner(x + y)\n}\n"
                + "proc Inner(value) {\nlocal x = value\nlog text(x)\n}\n";
            var (result, host) = await Run(source, "Start", MacroValue.From(4.0));
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:7" }), "nested call");
        });
        await check("Entry accepts bool and duration without coercion", async () =>
        {
            var source = "macro Start(enabled, delay) {\nif enabled {\nwait delay\nlog \"done\"\n}\n}\n";
            var (result, host) = await Run(source, "Start", MacroValue.From(true), MacroValue.From(TimeSpan.FromMilliseconds(15)));
            Assert(result.Status == MacroRunStatus.Completed && host.Elapsed == TimeSpan.FromMilliseconds(15), "duration");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:done" }), "bool branch");
        });
        await check("Missing required entry argument rejects before host effects", async () =>
        {
            var (result, host) = await Run(Source, "Greet");
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS", "arity");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Too many entry arguments rejects before host effects", async () =>
        {
            var (result, host) = await Run(Source, "Greet", MacroValue.From("A"), MacroValue.From(2.0), MacroValue.From(3.0));
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS", "arity");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Entry arguments without an entry name are rejected", async () =>
        {
            var (result, host) = await Run("log \"should not run\"\n", null, MacroValue.From("x"));
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS", "entry required");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Only named macros can be selected as entry points", async () =>
        {
            var (result, host) = await Run("proc Helper() {\nlog \"bad\"\n}\n", "Helper");
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY", "proc not entry");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Unit entry arguments reject before host effects", async () =>
        {
            var (result, host) = await Run(Source, "Greet", MacroValue.Unit);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGTYPE", "unit");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Null entry arguments reject before host effects", async () =>
        {
            var (result, host) = await Run(Source, "Greet", new MacroValue[] { null! });
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGTYPE", "null");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Null entry argument list denotes no values, not one null value", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("macro Start(x = 7) {\nlog text(x)\n}\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, "Start", entryArguments: null);
            Assert(result.Status == MacroRunStatus.Completed, "null list uses defaults");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:7" }), "default executed");
        });
        await check("Oversized entry string fails budget before host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(Source, registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, "Greet",
                maxStringBytes: 8, entryArguments: new[] { MacroValue.From("a string longer than eight bytes") });
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-STRING-BUDGET", "budget");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Oversized entry is rejected before any capability query", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("test", "1", "ping", "ping", CommandKind.Action,
                0, 0, "probe", (args, token) => Task.FromResult(MacroValue.Unit)));
            var compiled = new MacroCompiler().Compile("macro Start(name) {\nping\n}\n", registry);
            Assert(compiled.Success, "compile");
            var host = new CapabilityProbeHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                "Start", maxStringBytes: 3, entryArguments: new[] { MacroValue.From("long") });
            Assert(result.Status == MacroRunStatus.BudgetExceeded && host.Queries == 0, "preflight skipped");
        });
        await check("Oversized public argument list is rejected before enumeration", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(Source, registry);
            Assert(compiled.Success, "compile");
            var host = new CapabilityProbeHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, "Greet",
                entryArguments: Enumerable.Repeat(MacroValue.From("x"), 17).ToArray());
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-ENTRY-ARGS", "count");
            Assert(host.Queries == 0, "preflight skipped");
        });
        await check("Wrong dynamic entry type faults without further side effects", async () =>
        {
            var (result, host) = await Run("macro Start(x) {\nlog text(x + 1)\nlog \"bad\"\n}\n",
                "Start", MacroValue.From("not a number"));
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-TYPE", "type");
            Assert(host.Trace.Count == 0, "no effects");
        });
        await check("Entry argument list cannot be mutated into later invocation", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("macro Start(x) {\nwait 1ms\nlog x\n}\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var input = new List<MacroValue> { MacroValue.From("first") };
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, "Start", entryArguments: input);
            input[0] = MacroValue.From("second");
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:first" }), "isolated entry");
        });
        await check("Two sessions with different entry values remain isolated", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(Source, registry);
            Assert(compiled.Success, "compile");
            var leftHost = new RecordingHost();
            var rightHost = new RecordingHost();
            var runtime = new MacroRuntime();
            var left = runtime.RunAsync(compiled.Program!, registry, leftHost, "Greet",
                entryArguments: new[] { MacroValue.From("left"), MacroValue.From(1.0) });
            var right = runtime.RunAsync(compiled.Program!, registry, rightHost, "Greet",
                entryArguments: new[] { MacroValue.From("right"), MacroValue.From(9.0) });
            await Task.WhenAll(left, right);
            Assert(left.Result.Status == MacroRunStatus.Completed && right.Result.Status == MacroRunStatus.Completed,
                "both completed");
            Assert(left.Result.RunId != right.Result.RunId, "distinct IDs");
            Assert(leftHost.Trace.SequenceEqual(new[] { "LOG:left", "LOG:1" }), "left trace");
            Assert(rightHost.Trace.SequenceEqual(new[] { "LOG:right", "LOG:9" }), "right trace");
        });
        await check("Cancelled entry invocation has no host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile(Source, registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, "Greet",
                cancellationToken: cancellation.Token, entryArguments: new[] { MacroValue.From("A") });
            Assert(result.Status == MacroRunStatus.Cancelled && result.RunId != Guid.Empty, "cancelled");
            Assert(host.Trace.Count == 0, "no effects");
        });
    }

    private static async Task<(MacroRunResult, RecordingHost)> Run(string source, string? entry, params MacroValue[] values)
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, entry,
            entryArguments: values);
        return (result, host);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class CapabilityProbeHost : IExecutionHost
{
    internal int Queries { get; private set; }
    public IReadOnlyCollection<string> Capabilities
    {
        get { Queries++; return new[] { "probe" }; }
    }
    public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
}
