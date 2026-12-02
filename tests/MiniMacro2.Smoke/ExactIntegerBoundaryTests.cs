using System.Text;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ExactIntegerBoundaryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Exact integer conversion accepts both Int32 endpoints", () =>
        {
            Assert(MacroValue.From((double)int.MinValue).AsInt32Exact() == int.MinValue, "lower endpoint");
            Assert(MacroValue.From((double)int.MaxValue).AsInt32Exact() == int.MaxValue, "upper endpoint");
            Assert(MacroValue.From(-0.0).AsInt32Exact() == 0, "signed zero");
            return Task.CompletedTask;
        });
        await check("Exact integer conversion refuses truncation, overflow and wrong type", () =>
        {
            foreach (double value in new[] { 1.5, -1.5, 2147483648.0, -2147483649.0 })
                Reject<InvalidOperationException>(() => MacroValue.From(value).AsInt32Exact());
            Reject<InvalidOperationException>(() => MacroValue.From("12").AsInt32Exact());
            return Task.CompletedTask;
        });
        await check("Host string values reject malformed surrogate pairs", () =>
        {
            Reject<EncoderFallbackException>(() => MacroValue.From("\uD800"));
            Reject<EncoderFallbackException>(() => MacroValue.From("\uDC00"));
            Assert(MacroValue.From("\uD83D\uDE00").AsString().Length == 2, "valid pair");
            return Task.CompletedTask;
        });
        await check("Host duration values reject negative ticks", () =>
        {
            Reject<ArgumentOutOfRangeException>(() => MacroValue.From(TimeSpan.FromTicks(-1)));
            Assert(MacroValue.From(TimeSpan.Zero).AsDuration() == TimeSpan.Zero, "zero duration");
            return Task.CompletedTask;
        });
        await check("Random integer range is half-open and seeded", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("log text(random(-2, 3))\n", registry);
            var first = new RecordingHost();
            var second = new RecordingHost();
            var runtime = new MacroRuntime();
            var a = await runtime.RunAsync(compiled, registry, first, randomSeed: 42);
            var b = await runtime.RunAsync(compiled, registry, second, randomSeed: 42);
            Assert(a.Status == MacroRunStatus.Completed && b.Status == MacroRunStatus.Completed, "runs");
            Assert(first.Trace.SequenceEqual(second.Trace), "seed reproducibility");
            var number = int.Parse(first.Trace.Single().Substring(4), System.Globalization.CultureInfo.InvariantCulture);
            Assert(number >= -2 && number < 3, "half-open interval");
        });
        foreach (string source in new[]
        {
            "log text(random(1.5, 3))\n", "log text(random(-1, 2.5))\n",
            "log text(random(2147483648, 2147483649))\n",
            "log text(random(3, 3))\n"
        })
        {
            string script = source;
            await check("Random invalid integer bounds: " + script.Trim(), async () =>
            {
                var registry = new CommandRegistry();
                var host = new RecordingHost();
                var result = await new MacroRuntime().RunAsync(Compile(script, registry), registry, host);
                Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-TYPE", "controlled fault");
                Assert(host.Trace.Count == 0, "no log after invalid random");
            });
        }
        foreach (string source in new[]
        {
            "click 1.5, 2\n", "click 1, 2147483648\n",
            "move 2, -1.5\n", "scroll 0.25\n",
            "log pixel(1.5, 2)\n", "log pixel(1, -2147483649)\n"
        })
        {
            string script = source;
            await check("Automation rejects fractional/out-of-range coordinate: " + script.Trim(), async () =>
            {
                var registry = new CommandRegistry();
                var host = new RecordingHost();
                AutomationProvider.Register(registry, host);
                var result = await new MacroRuntime().RunAsync(Compile(script, registry), registry, host);
                Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "controlled fault");
                Assert(result.ProviderId == "org.minimacro2.automation", "provider attribution");
                Assert(host.Trace.Count == 0, "no host effect or subsequent log");
            });
        }
        await check("Automation accepts exact Int32 endpoints", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var result = await new MacroRuntime().RunAsync(
                Compile("click -2147483648, 2147483647\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "exact boundary run");
            Assert(host.Trace.SequenceEqual(new[] { "CLICK:-2147483648,2147483647" }), "exact coordinates");
        });
        await check("Computed fractional coordinate is rejected before mouse action", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var result = await new MacroRuntime().RunAsync(
                Compile("click random(0, 2) + 0.5, 1\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && host.Trace.Count == 0, "computed fractional coordinate");
        });
        await check("Invalid Unicode provider result faults safely before logging", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("text.host", "1", "bad", "bad_text",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From("\uD800")),
                resultKind: MacroValueKind.String));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(
                Compile("log bad_text()\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "provider error");
            Assert(result.ProviderId == "text.host" && host.Trace.Count == 0, "identity/no side effects");
        });
        await check("Invalid negative provider duration faults safely", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("clock.host", "1", "bad", "bad_duration",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From(TimeSpan.FromTicks(-1))),
                resultKind: MacroValueKind.Duration));
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(
                Compile("wait bad_duration()\n", registry), registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "provider error");
            Assert(result.ProviderId == "clock.host" && host.Trace.Count == 0, "identity/no side effects");
        });
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
