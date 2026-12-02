using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class TimeFunctionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("ticks uses the session monotonic clock in milliseconds", async () =>
        {
            var host = new RecordingHost();
            var result = await Execute("""
                log text(ticks())
                wait 125ms
                log text(ticks())
                """, host: host);
            Assert(result.Run.Status == MacroRunStatus.Completed, "ticks status");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:0", "LOG:125" }),
                "ticks virtual-clock trace: " + string.Join(",", host.Trace));
        });

        await check("calendar functions use host wall-clock offset and ISO weekday", async () =>
        {
            var host = new RecordingHost
            {
                CurrentTime = new DateTimeOffset(2026, 11, 27, 8, 15, 30, 123,
                    TimeSpan.FromHours(3))
            };
            var result = await Execute("""
                log text(hour())
                log text(minute())
                log text(second())
                log text(day())
                log text(month())
                log text(year())
                log text(weekday())
                log datetime("yyyy-MM-dd HH:mm:ss.fff zzz")
                """, host: host);
            Assert(result.Run.Status == MacroRunStatus.Completed, "calendar status");
            Assert(host.Trace.SequenceEqual(new[] {
                "LOG:8", "LOG:15", "LOG:30", "LOG:27", "LOG:11", "LOG:2026",
                "LOG:5", "LOG:2026-11-27 08:15:30.123 +03:00"
            }), "calendar trace: " + string.Join(",", host.Trace));
        });

        await check("host without wall clock uses explicit UTC fallback", async () =>
        {
            var host = new UtcFallbackTimeHost();
            var registry = new CommandRegistry();
            var compiled = Compile("log datetime(\"zzz\")\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "UTC fallback status");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:+00:00" }), "UTC fallback offset");
        });

        await check("invalid datetime format is catchable with stable code", async () =>
        {
            var result = await Execute("""
                try {
                    local value = datetime("'")
                    log "bad"
                } catch (code, message) {
                    log code
                    log text(startswith(message, "Invalid date/time format"))
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "time format catch status");
            Assert(result.Host.Trace.SequenceEqual(new[] {
                "LOG:MM2-E-TIME-FORMAT", "LOG:true"
            }), "time format catch trace");
        });

        await check("wall clock provider failure is noncatchable and redacted", async () =>
        {
            var host = new ThrowingWallClockHost();
            var registry = new CommandRegistry();
            var compiled = Compile("""
                try {
                    local value = hour()
                } catch {
                    log "caught"
                }
                log "bad"
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-CLOCK",
                "wall clock failure status");
            Assert(!run.ErrorMessage.Contains("secret", StringComparison.Ordinal),
                "wall clock failure leaked host detail");
            Assert(host.Trace.Count == 0, "wall clock failure produced effects");
        });

        await check("ticks detects a regressing host monotonic clock", async () =>
        {
            var host = new RecordingHost();
            host.AdvanceTime(TimeSpan.FromMilliseconds(100));
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("time.test", "1", "rewind", "rewind",
                CommandKind.Action, 0, 0, "", (a, t) =>
                {
                    host.AdvanceTime(TimeSpan.FromMilliseconds(-200));
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = Compile("""
                log text(ticks())
                rewind
                local value = ticks()
                log "bad"
                """, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-CLOCK",
                "regressing ticks status");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:100" }),
                "regressing ticks effects");
        });

        await check("time functions validate arity and datetime type at compile time", () =>
        {
            foreach (string source in new[] {
                "log text(ticks(1))\n",
                "log text(hour(1))\n",
                "log datetime()\n",
                "log datetime(1)\n",
                "log datetime(\"O\", \"x\")\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null, "invalid time call compiled");
                Assert(result.Diagnostics.Any(d =>
                    d.Code == "MM2-E-ARGCOUNT" || d.Code == "MM2-E-BUILTIN-TYPE"),
                    "invalid time diagnostic");
            }
            return Task.CompletedTask;
        });

        await check("datetime output observes lower per-run string budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("local value = datetime(\"O\")\nlog \"bad\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                maxStringBytes: 10);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-STRING-BUDGET", "datetime output budget");
            Assert(host.Trace.Count == 0, "datetime output budget produced effect");
        });

        await check("datetime format length has a pre-output resource bound", async () =>
        {
            string format = new string('y', 4097);
            var result = await Execute(
                "local value = datetime(\"" + format + "\")\nlog \"bad\"\n");
            Assert(result.Run.Status == MacroRunStatus.BudgetExceeded
                && result.Run.ErrorCode == "MM2-E-STRING-BUDGET", "datetime format budget");
            Assert(result.Host.Trace.Count == 0, "datetime format budget produced effect");
        });

        await check("external function overrides extension time builtin", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy.time", "1", "hour", "hour",
                CommandKind.Function, 1, 1, "", (a, t) =>
                    Task.FromResult(MacroValue.From("provider:" + a[0].AsString())),
                argumentTypes: new[] { MacroValueKind.String },
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = Compile("log hour(\"x\")\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:provider:x" }),
                "provider time-name precedence");
        });

        await check("user procedure overrides extension time builtin", async () =>
        {
            var result = await Execute("""
                log hour("x")
                proc hour(value) {
                    return value + ":proc"
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed
                && result.Host.Trace.SequenceEqual(new[] { "LOG:x:proc" }),
                "user proc time-name precedence");
        });

        await check("time builtins observe cancellation and step budget", async () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await Execute("log text(ticks())\n",
                cancellationToken: cts.Token);
            Assert(cancelled.Run.Status == MacroRunStatus.Cancelled
                && cancelled.Run.ErrorCode == "MM2-E-CANCELLED",
                "time pre-cancellation");

            var registry = new CommandRegistry();
            var compiled = Compile("local x = ticks()\nlog text(x)\n", registry);
            var host = new RecordingHost();
            var budgeted = await new MacroRuntime().RunAsync(compiled, registry, host,
                stepLimit: 1);
            Assert(budgeted.Status == MacroRunStatus.BudgetExceeded
                && budgeted.ErrorCode == "MM2-E-BUDGET", "time call step budget");
            Assert(host.Trace.Count == 0, "budgeted time call produced effect");
        });
    }

    private static async Task<(MacroRunResult Run, RecordingHost Host)> Execute(string source,
        RecordingHost? host = null, CancellationToken cancellationToken = default)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        host ??= new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host,
            cancellationToken: cancellationToken);
        return (run, host);
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join("; ", result.Diagnostics));
        return result.Program!;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

internal sealed class UtcFallbackTimeHost : IExecutionHost
{
    internal List<string> Trace { get; } = new List<string>();
    public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Trace.Add("LOG:" + message);
        return Task.CompletedTask;
    }
}

internal sealed class ThrowingWallClockHost : IExecutionHost, IWallClock
{
    internal List<string> Trace { get; } = new List<string>();
    public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
    public DateTimeOffset CurrentTime => throw new InvalidOperationException("secret-wall-clock");
    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        => Task.CompletedTask;
    public Task LogAsync(string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Trace.Add("LOG:" + message);
        return Task.CompletedTask;
    }
}
