using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ExitLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("exit completes current run and skips following statements", async () =>
        {
            var result = await Execute("log \"before\"\nexit\nlog \"after\"\n");
            Assert(result.Run.Status == MacroRunStatus.Completed && result.Run.ErrorCode == "",
                "top-level exit status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:before" }), "top-level exit trace");

            var parenthesized = await Execute("log \"before\"\nexit()\nlog \"after\"\n");
            Assert(parenthesized.Run.Status == MacroRunStatus.Completed, "exit() status");
            Assert(parenthesized.Host.Trace.SequenceEqual(new[] { "LOG:before" }),
                "exit() continued execution");
        });

        await check("exit crosses nested procedures loops and conditionals", async () =>
        {
            const string source = """
                log "root"
                run Outer()
                log "root-after"
                proc Outer() {
                    repeat 2 {
                        if true {
                            log "inside"
                            run Inner()
                        }
                        log "loop-after"
                    }
                }
                proc Inner() {
                    exit
                    log "inner-after"
                }
                """;
            var result = await Execute(source);
            Assert(result.Run.Status == MacroRunStatus.Completed, "nested exit status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:root", "LOG:inside" }),
                "nested exit did not stop all callers");
        });

        await check("guaranteed exit procedure is valid in expression position", async () =>
        {
            const string source = """
                local ignored = StopNow()
                log "after"
                proc StopNow() {
                    exit
                }
                """;
            var result = await Execute(source);
            Assert(result.Run.Status == MacroRunStatus.Completed && result.Host.Trace.Count == 0,
                "exit procedure expression continued");
        });

        await check("exit performs held-input cleanup", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var compiled = Compile("keydown \"Ctrl\"\nexit\nlog \"bad\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "cleanup exit status");
            Assert(host.HeldKeys.Count == 0, "held key survived exit");
            Assert(host.Trace.SequenceEqual(new[] { "KEYDOWN:Ctrl", "KEYUP:Ctrl" }),
                "exit cleanup trace");
        });

        await check("legacy external action named exit keeps arguments and control flow", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            RegisterLegacyExit(registry, host);
            var compiled = Compile("exit \"bare\"\nexit(\"paren\")\nlog \"after\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "legacy exit action status");
            Assert(host.Trace.SequenceEqual(new[] { "LEGACY:bare", "LEGACY:paren", "LOG:after" }),
                "language exit stole legacy provider action");
        });

        await check("legacy exit remains ordinary flow inside try and procedure", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            RegisterLegacyExit(registry, host);
            const string source = """
                try {
                    exit "try"
                    log "after-action"
                } finally {
                    log "finally"
                }
                log text(Value())
                proc Value() {
                    exit "proc"
                    return 7
                }
                """;
            var compiled = Compile(source, registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "legacy exit try/proc status");
            Assert(host.Trace.SequenceEqual(new[] {
                "LEGACY:try", "LOG:after-action", "LOG:finally", "LEGACY:proc", "LOG:7"
            }), "legacy exit was treated as terminal control flow");
        });

        await check("legacy exit participates in capability preflight", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("legacy.exit.cap", "1", "exit-action", "exit",
                CommandKind.Action, 1, 1, "legacy-exit-capability",
                (a, t) => Task.FromResult(MacroValue.Unit),
                argumentTypes: new[] { MacroValueKind.String }));
            var compiled = Compile("log \"before\"\nexit \"value\"\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing,
                "legacy exit capability was pruned as built-in exit");
            Assert(host.Trace.Count == 0, "effect ran before legacy exit capability denial");
        });

        await check("legacy exit action remains renameable by stable command id", () =>
        {
            var oldRegistry = new CommandRegistry();
            var targetRegistry = new CommandRegistry();
            var noOp = new Func<IReadOnlyList<MacroValue>, CancellationToken, Task<MacroValue>>(
                (a, t) => Task.FromResult(MacroValue.Unit));
            oldRegistry.Register(new CommandDescriptor("legacy.rename", "1", "exit-action", "exit",
                CommandKind.Action, 1, 1, "", noOp,
                argumentTypes: new[] { MacroValueKind.String }));
            targetRegistry.Register(new CommandDescriptor("legacy.rename", "1", "exit-action", "stop_exit",
                CommandKind.Action, 1, 1, "", noOp,
                argumentTypes: new[] { MacroValueKind.String }));
            var result = ExternalCommandRenamer.Propose("exit \"value\"\n", oldRegistry,
                targetRegistry, "legacy.rename", "exit-action", CommandKind.Action);
            Assert(result.Success && result.Source == "stop_exit \"value\"\n",
                "legacy exit rename proposal failed");
            return Task.CompletedTask;
        });

        await check("mixed-case action and function named exit remain available", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            registry.Register(new CommandDescriptor("legacy.case", "1", "case-action", "Exit",
                CommandKind.Action, 1, 1, "", (a, t) =>
                {
                    host.Trace.Add("CASE:" + a[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }));
            registry.Register(new CommandDescriptor("legacy.function", "1", "exit-function", "exit",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From(7.0)),
                resultKind: MacroValueKind.Number, hasEffects: false));
            var compiled = Compile("Exit \"kept\"\nlog text(exit())\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "legacy name status");
            Assert(host.Trace.SequenceEqual(new[] { "CASE:kept", "LOG:7" }),
                "legacy case/function exit name changed");
        });

        await check("local variable named exit keeps assignment syntax", async () =>
        {
            var scalar = await Execute("local exit = 1\nexit = 2\nlog text(exit)\n");
            Assert(scalar.Run.Status == MacroRunStatus.Completed
                && scalar.Host.Trace.SequenceEqual(new[] { "LOG:2" }),
                "scalar local named exit assignment changed");

            var indexed = await Execute("local exit = [1]\nexit[0] = 3\nlog text(exit[0])\n");
            Assert(indexed.Run.Status == MacroRunStatus.Completed
                && indexed.Host.Trace.SequenceEqual(new[] { "LOG:3" }),
                "indexed local named exit assignment changed");
        });

        await check("built-in exit rejects arguments when no external action owns name", () =>
        {
            foreach (string source in new[] { "exit 1\n", "exit(\"x\")\n" })
            {
                var compiled = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!compiled.Success && compiled.Program == null
                    && compiled.Diagnostics.Any(d => d.Code == "MM2-E-ARGCOUNT"),
                    "built-in exit arguments accepted: " + source.Trim());
            }
            return Task.CompletedTask;
        });

        await check("exit prunes unreachable capabilities directly and through proc", async () =>
        {
            async Task Verify(string source)
            {
                var registry = new CommandRegistry();
                registry.Register(new CommandDescriptor("locked.provider", "1", "locked", "locked_action",
                    CommandKind.Action, 0, 0, "unavailable-capability",
                    (a, t) => Task.FromResult(MacroValue.Unit)));
                var compiled = Compile(source, registry);
                var host = new RecordingHost();
                var run = await new MacroRuntime().RunAsync(compiled, registry, host);
                Assert(run.Status == MacroRunStatus.Completed, "unreachable capability blocked exit");
                Assert(host.Trace.Count == 0, "unreachable action executed");
            }

            await Verify("exit\nlocked_action\n");
            await Verify("run StopNow()\nlocked_action\nproc StopNow() {\nexit\n}\n");
        });

        await check("cancellation and resource budget take precedence over exit", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("exit\n", registry);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = await new MacroRuntime().RunAsync(compiled, registry,
                new RecordingHost(), cancellationToken: cts.Token);
            Assert(cancelled.Status == MacroRunStatus.Cancelled
                && cancelled.ErrorCode == "MM2-E-CANCELLED", "exit suppressed cancellation");

            registry = new CommandRegistry();
            compiled = Compile("local value = 1\nexit\n", registry);
            var budgeted = await new MacroRuntime().RunAsync(compiled, registry,
                new RecordingHost(), stepLimit: 1);
            Assert(budgeted.Status == MacroRunStatus.BudgetExceeded
                && budgeted.ErrorCode == "MM2-E-BUDGET", "exit suppressed step budget");
        });

        await check("exit does not affect independent runs", async () =>
        {
            var firstRegistry = new CommandRegistry();
            var secondRegistry = new CommandRegistry();
            var first = Compile("exit\nlog \"bad\"\n", firstRegistry);
            var second = Compile("log \"other\"\n", secondRegistry);
            var firstHost = new RecordingHost();
            var secondHost = new RecordingHost();
            var results = await Task.WhenAll(
                new MacroRuntime().RunAsync(first, firstRegistry, firstHost),
                new MacroRuntime().RunAsync(second, secondRegistry, secondHost));
            Assert(results.All(r => r.Status == MacroRunStatus.Completed), "independent run status");
            Assert(firstHost.Trace.Count == 0, "exit run continued");
            Assert(secondHost.Trace.SequenceEqual(new[] { "LOG:other" }),
                "exit affected independent run");
        });
    }

    private static void RegisterLegacyExit(CommandRegistry registry, RecordingHost host)
    {
        registry.Register(new CommandDescriptor("legacy.exit", "1", "exit-action", "exit",
            CommandKind.Action, 1, 1, "", (a, t) =>
            {
                host.Trace.Add("LEGACY:" + a[0].AsString());
                return Task.FromResult(MacroValue.Unit);
            }, argumentTypes: new[] { MacroValueKind.String }));
    }

    private static async Task<(MacroRunResult Run, RecordingHost Host)> Execute(string source)
    {
        var registry = new CommandRegistry();
        var compiled = Compile(source, registry);
        var host = new RecordingHost();
        var run = await new MacroRuntime().RunAsync(compiled, registry, host);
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
