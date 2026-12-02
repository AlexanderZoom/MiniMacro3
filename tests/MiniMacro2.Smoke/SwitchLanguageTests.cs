using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class SwitchLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("switch selects first matching case without fallthrough and uses default", async () =>
        {
            var result = await Execute("""
                switch "ready" {
                    case "ready" { log "ready" }
                    case "ready" { log "duplicate-never" }
                    case "waiting" { log "waiting" }
                    default { log "default-never" }
                }
                switch "missing" {
                    case "ready" { log "bad" }
                    default { log "default" }
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "switch status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:ready", "LOG:default" }),
                "switch fallthrough/default trace");
        });

        await check("switch evaluates selector once and cases only through first match", async () =>
        {
            var order = new List<string>();
            int selectorCalls = 0;
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("switch.test", "1", "selector", "switch_selector",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    selectorCalls++;
                    order.Add("selector");
                    return Task.FromResult(MacroValue.From("b"));
                }, resultKind: MacroValueKind.String, hasEffects: false));
            registry.Register(new CommandDescriptor("switch.test", "1", "case-value", "switch_case_value",
                CommandKind.Function, 1, 1, "", (a, t) =>
                {
                    string value = a[0].AsString();
                    order.Add("case:" + value);
                    return Task.FromResult(MacroValue.From(value));
                }, argumentTypes: new[] { MacroValueKind.String },
                resultKind: MacroValueKind.String, hasEffects: false));
            var compiled = Compile("""
                switch switch_selector() {
                    case switch_case_value("a") { log "A" }
                    case switch_case_value("b") { log "B" }
                    case switch_case_value("c") { log "C" }
                    default { log "D" }
                }
                """, registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed && selectorCalls == 1,
                "selector evaluation count");
            Assert(order.SequenceEqual(new[] { "selector", "case:a", "case:b" }),
                "case evaluation order");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:B" }), "matched case trace");
        });

        await check("switch supports structural collection equality", async () =>
        {
            var result = await Execute("""
                switch [1, {"x": 2}] {
                    case [1, {"x": 2}] { log "match" }
                    default { log "bad" }
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Completed, "collection switch status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:match" }),
                "collection switch equality");
        });

        await check("switch propagates return break and continue as ordinary control flow", async () =>
        {
            var returned = await Execute("""
                log text(Pick(2))
                proc Pick(value) {
                    switch value {
                        case 1 { return 10 }
                        case 2 { return 20 }
                        default { return 30 }
                    }
                }
                """);
            Assert(returned.Run.Status == MacroRunStatus.Completed
                && returned.Host.Trace.SequenceEqual(new[] { "LOG:20" }),
                "switch return flow");

            var looped = await Execute("""
                repeat 3 {
                    switch 1 {
                        case 1 { break }
                        default { log "bad" }
                    }
                    log "loop-bad"
                }
                log "after"
                """);
            Assert(looped.Run.Status == MacroRunStatus.Completed
                && looped.Host.Trace.SequenceEqual(new[] { "LOG:after" }),
                "switch break flow");
        });

        await check("switch rejects statically known mismatched case type", () =>
        {
            var result = new MacroCompiler().Compile(
                "switch 1 {\ncase \"1\" { log \"bad\" }\n}\n",
                new CommandRegistry());
            Assert(!result.Success && result.Program == null
                && result.Diagnostics.Any(d => d.Code == "MM2-E-BINARY-TYPE"),
                "static switch type mismatch");
            return Task.CompletedTask;
        });

        await check("switch faults on dynamic mismatched case type", async () =>
        {
            var result = await Execute("""
                run Pick("one")
                proc Pick(value) {
                    switch value {
                        case 1 { log "bad" }
                        default { log "default" }
                    }
                }
                """);
            Assert(result.Run.Status == MacroRunStatus.Faulted
                && result.Run.ErrorCode == "MM2-E-TYPE",
                "dynamic switch type mismatch");
            Assert(result.Host.Trace.Count == 0, "dynamic mismatch produced effects");
        });

        await check("switch syntax rejects malformed clauses before execution", () =>
        {
            foreach (string source in new[] {
                "switch 1 {\nlog \"bad\"\n}\n",
                "switch 1 {\ncase 1 log \"bad\"\n}\n",
                "switch 1 {\ndefault {}\ncase 1 {}\n}\n",
                "switch 1 {\ndefault {}\ndefault {}\n}\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null,
                    "malformed switch compiled: " + source.Replace("\n", " "));
            }
            return Task.CompletedTask;
        });

        await check("switch case default names preserve legacy actions and locals", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            foreach (string name in new[] { "switch", "case", "default" })
            {
                string captured = name;
                registry.Register(new CommandDescriptor("legacy.switch", "1", captured, captured,
                    CommandKind.Action, 1, 1, "", (a, t) =>
                    {
                        host.Trace.Add(captured.ToUpperInvariant() + ":" + a[0].AsString());
                        return Task.FromResult(MacroValue.Unit);
                    }, argumentTypes: new[] { MacroValueKind.String }));
            }
            var compiled = Compile("switch \"s\"\ncase \"c\"\ndefault \"d\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "SWITCH:s", "CASE:c", "DEFAULT:d" }),
                "legacy switch action compatibility");

            var locals = await Execute("""
                local switch = 1
                switch = 2
                local case = 3
                case = 4
                local default = 5
                default = 6
                log text(switch + case + default)
                """);
            Assert(locals.Run.Status == MacroRunStatus.Completed
                && locals.Host.Trace.SequenceEqual(new[] { "LOG:12" }),
                "contextual switch local compatibility");
        });

        await check("switch preflight includes external functions and case bodies", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("switch.host", "1", "selector", "host_selector",
                CommandKind.Function, 0, 0, "", (a, t) => Task.FromResult(MacroValue.From(1.0)),
                resultKind: MacroValueKind.Number, hasEffects: false));
            registry.Register(new CommandDescriptor("switch.host", "1", "locked", "locked_action",
                CommandKind.Action, 0, 0, "switch-locked",
                (a, t) => Task.FromResult(MacroValue.Unit)));
            var compiled = Compile("""
                switch host_selector() {
                    case 1 { log "possible" }
                    case 2 { locked_action }
                }
                """, registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing
                && run.ErrorCode == "MM2-E-CAPABILITY", "switch preflight missed case body");
            Assert(host.Trace.Count == 0, "switch effect ran before capability denial");
        });

        await check("switch scanning obeys step budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("""
                switch 99 {
                    case 1 {}
                    case 2 {}
                    case 3 {}
                    default { log "bad" }
                }
                """, registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host, stepLimit: 2);
            Assert(run.Status == MacroRunStatus.BudgetExceeded
                && run.ErrorCode == "MM2-E-BUDGET", "switch case scan ignored step budget");
            Assert(host.Trace.Count == 0, "budgeted switch reached default");
        });

        await check("switch selector observes cancellation", async () =>
        {
            using var cts = new CancellationTokenSource();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("switch.cancel", "1", "selector", "cancel_selector",
                CommandKind.Function, 0, 0, "", (a, t) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.From(1.0));
                }, resultKind: MacroValueKind.Number, hasEffects: false));
            var compiled = Compile("switch cancel_selector() {\ncase 1 { log \"bad\" }\n}\n",
                registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled
                && run.ErrorCode == "MM2-E-CANCELLED", "switch suppressed cancellation");
            Assert(host.Trace.Count == 0, "cancelled switch produced effect");
        });

        await check("public switch AST freezes caller-owned case list", () =>
        {
            var span = new SourceSpan("<test>", 1, 1, 0, 1);
            var selector = new LiteralExpression(span, 1.0);
            var block = new BlockStatement(span, Array.Empty<Statement>());
            var mutable = new List<SwitchCaseClause>
            {
                new SwitchCaseClause(span, new LiteralExpression(span, 1.0), block)
            };
            var statement = new SwitchStatement(span, selector, mutable, block);
            mutable.Clear();
            Assert(statement.Cases.Count == 1 && statement.DefaultBlock == block,
                "switch AST retained caller collection");
            return Task.CompletedTask;
        });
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
