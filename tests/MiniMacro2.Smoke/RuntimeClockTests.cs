using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RuntimeClockTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await RunTimingAsync(check);
        await RunEncodingAsync(check);
    }

    private static async Task RunTimingAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Sliding log window rejects boundary burst", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("wait 59s\nlog \"a\"\nwait 1s\nlog \"b\"\nwait 1s\nlog \"c\"\n",
                new CommandRegistry(), host, maxLogs: 2);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-LOG-BUDGET", "strict window");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:a", "LOG:b" }), "no third effect");
        });
        await check("Sliding log window expires exactly at sixty seconds", async () =>
        {
            var host = new RecordingHost();
            var result = await Run("log \"a\"\nwait 60s\nlog \"b\"\n",
                new CommandRegistry(), host, maxLogs: 1);
            Assert(result.Status == MacroRunStatus.Completed, "exact boundary accepted");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:a", "LOG:b" }), "both logs");
        });
        await check("Waituntil includes predicate time and never probes after the deadline", async () =>
        {
            var host = new RecordingHost();
            int probes = 0;
            var registry = Predicate(() => { probes++; host.AdvanceTime(TimeSpan.FromMilliseconds(80)); return false; });
            var result = await Run("log text(waituntil(probe(), 100ms, 50ms))\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "polling completes");
            // First predicate consumes 80ms; the remaining 20ms is one host
            // wait. At 100ms the next callback must NOT start after deadline.
            Assert(probes == 1 && host.WaitCount == 1 &&
                host.Elapsed == TimeSpan.FromMilliseconds(100),
                "predicate time is included; no post-deadline callback");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:False" }) ||
                host.Trace.SequenceEqual(new[] { "LOG:false" }), "false result");
        });
        await check("Late predicate success does not bypass timeout", async () =>
        {
            var host = new RecordingHost();
            int probes = 0;
            var registry = Predicate(() =>
            {
                probes++;
                host.AdvanceTime(TimeSpan.FromMilliseconds(150));
                return true;
            });
            var result = await Run("log text(waituntil(probe(), 100ms))\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && probes == 1, "single late probe");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:False" }) ||
                host.Trace.SequenceEqual(new[] { "LOG:false" }), "late success rejected");
        });
        await check("Waituntil uses bounded non-spinning polling intervals", async () =>
        {
            var host = new RecordingHost();
            var registry = Predicate(() => false);
            var result = await Run("log text(waituntil(probe(), 25ms, 10ms))\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "completed timeout");
            Assert(host.WaitCount == 3 && host.Elapsed == TimeSpan.FromMilliseconds(25), "10/10/5ms waits");
        });
        await check("Zero timeout evaluates exactly once", async () =>
        {
            var host = new RecordingHost();
            int probes = 0;
            var registry = Predicate(() => { probes++; return true; });
            var result = await Run("log text(waituntil(probe(), 0ms))\n", registry, host);
            Assert(result.Status == MacroRunStatus.Completed && probes == 1, "single check");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:True" }) ||
                host.Trace.SequenceEqual(new[] { "LOG:true" }), "immediate success");
        });
        await check("Regressing host clock faults without later side effects", async () =>
        {
            var host = new RecordingHost();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("test", "1", "rewind", "rewind", CommandKind.Action,
                0, 0, "", (args, token) =>
                {
                    host.AdvanceTime(TimeSpan.FromSeconds(-1));
                    return Task.FromResult(MacroValue.Unit);
                }));
            var result = await Run("log \"before\"\nrewind\nlog \"after\"\n", registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLOCK", "clock failure");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:before" }), "no later effect");
        });
    }

    private static async Task RunEncodingAsync(Func<string, Func<Task>, Task> check)
    {
        await check("UTF-8 BOM and CRLF accepted with preserved token offset", () =>
        {
            var compiled = new MacroCompiler().Compile("\uFEFFlocal x = 2\r\nlog text(x)\r\n", new CommandRegistry());
            Assert(compiled.Success, "BOM source");
            var tokens = new MiniMacro2.Core.Syntax.Lexer("\uFEFFlog \"ok\"\r\n").Tokenize();
            Assert(tokens[0].Span.Offset == 1, "BOM offset preserved");
            return Task.CompletedTask;
        });
        await check("UTF-8 Russian text and mixed line endings", async () =>
        {
            var host = new RecordingHost();
            var script = "log 'Привет\\nмир' # комментарий\r\nlog \"OK\\t!\" // note\rlog \"конец\"\n";
            var result = await Run(script, new CommandRegistry(), host);
            Assert(result.Status == MacroRunStatus.Completed, "mixed newlines");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:Привет\nмир", "LOG:OK\t!", "LOG:конец" }), "decoded text");
        });
        await check("Invalid string escape and unclosed literal are diagnostics", () =>
        {
            var registry = new CommandRegistry();
            var invalid = new MacroCompiler().Compile("log \"bad\\q\"\n", registry);
            var unclosed = new MacroCompiler().Compile("log \"bad\n", registry);
            Assert(!invalid.Success && invalid.Diagnostics.Any(d => d.Code == "MM2-E-STRING"), "invalid escape");
            Assert(!unclosed.Success && unclosed.Diagnostics.Any(d => d.Code == "MM2-E-STRING"), "unclosed quote");
            return Task.CompletedTask;
        });
        await check("Malformed escaped surrogate rejected by lexer", () =>
        {
            var registry = new CommandRegistry();
            var bad = new MacroCompiler().Compile("log \"\\uD800\"\n", registry);
            var valid = new MacroCompiler().Compile("log \"\\uD83D\\uDE00\"\n", registry);
            Assert(!bad.Success && bad.Diagnostics.Any(d => d.Code == "MM2-E-STRING"), "invalid escape");
            Assert(valid.Success, "valid surrogate pair");
            return Task.CompletedTask;
        });
        await check("Unpaired Unicode surrogate rejected at compile gate", () =>
        {
            var compiled = new MacroCompiler().Compile("log \"\uD800\"\n", new CommandRegistry());
            Assert(!compiled.Success && compiled.Diagnostics.Any(d => d.Code == "MM2-E-SOURCE-ENCODING"), "Unicode diagnostic");
            return Task.CompletedTask;
        });
    }

    private static CommandRegistry Predicate(Func<bool> probe)
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("clock.test", "1", "probe", "probe",
            CommandKind.Function, 0, 0, "", (args, token) => Task.FromResult(MacroValue.From(probe())),
            resultKind: MacroValueKind.Bool));
        return registry;
    }

    private static async Task<MacroRunResult> Run(string source, CommandRegistry registry,
        RecordingHost host, int maxLogs = 1000)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
            maxLogEventsPerMinute: maxLogs);
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
