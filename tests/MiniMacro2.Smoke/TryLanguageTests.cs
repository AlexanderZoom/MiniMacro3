using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Syntax;

internal static class TryLanguageTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("try catch handles recoverable language fault and runs finally", async () =>
        {
            var result = await Execute("try {\nlocal x = number(\"bad\")\nlog \"never\"\n}"
                + " catch {\nlog \"caught\"\n} finally {\nlog \"finally\"\n}\n");
            Assert(result.Run.Status == MacroRunStatus.Completed, "recoverable catch status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:caught", "LOG:finally" }),
                "recoverable catch trace");
        });

        await check("catch bindings expose recoverable error code and safe message", async () =>
        {
            var result = await Execute("try {\nlocal x = number(\"bad\")\n}"
                + " catch (code, message) {\nlog code\nlog message\n}\n");
            Assert(result.Run.Status == MacroRunStatus.Completed, "catch binding status");
            Assert(result.Host.Trace.Count == 2
                && result.Host.Trace[0] == "LOG:MM2-E-TYPE"
                && result.Host.Trace[1] == "LOG:Invalid built-in values: number",
                "catch binding values");
        });

        await check("catch bindings are string-typed and scoped to catch", async () =>
        {
            var typed = await Execute("try {\nlocal x = number(\"bad\")\n}"
                + " catch (code, message) {\nlog code + \":\" + message\n}\n");
            Assert(typed.Run.Status == MacroRunStatus.Completed
                && typed.Host.Trace.SequenceEqual(new[] {
                    "LOG:MM2-E-TYPE:Invalid built-in values: number"
                }), "catch binding string typing");

            var escaped = new MacroCompiler().Compile(
                "try {\nlocal x = number(\"bad\")\n} catch (code, message) {}\nlog code\n",
                new CommandRegistry());
            Assert(!escaped.Success && escaped.Program == null
                && escaped.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN"),
                "catch binding escaped lexical scope");
        });

        await check("public TryStatement legacy constructor remains source compatible", () =>
        {
            var span = new SourceSpan("<test>", 1, 1, 0, 1);
            var empty = new BlockStatement(span, Array.Empty<Statement>());
            var legacy = new TryStatement(span, empty, empty, null);
            Assert(legacy.CatchCodeName == null && legacy.CatchMessageName == null,
                "legacy TryStatement constructor changed");
            var bound = new TryStatement(span, empty, empty, null, "code", "message");
            Assert(bound.CatchCodeName == "code" && bound.CatchMessageName == "message",
                "bound TryStatement constructor");
            return Task.CompletedTask;
        });

        await check("try success skips catch and runs finally", async () =>
        {
            var result = await Execute("try {\nlog \"try\"\n} catch {\nlog \"bad\"\n}"
                + " finally {\nlog \"finally\"\n}\n");
            Assert(result.Run.Status == MacroRunStatus.Completed, "success status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:try", "LOG:finally" }),
                "success trace");
        });

        await check("try finally without catch preserves language fault", async () =>
        {
            var result = await Execute("try {\nlocal x = number(\"bad\")\n}"
                + " finally {\nlog \"finally\"\n}\nlog \"never\"\n");
            Assert(result.Run.Status == MacroRunStatus.Faulted &&
                result.Run.ErrorCode == "MM2-E-TYPE", "fault preservation");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:finally" }), "fault finally trace");
        });

        await check("finally runs before procedure return", async () =>
        {
            var result = await Execute("log text(Value())\nproc Value() {\n"
                + "try {\nreturn 7\n} finally {\nlog \"finally\"\n}\n}\n");
            Assert(result.Run.Status == MacroRunStatus.Completed, "return status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:finally", "LOG:7" }),
                "return finally trace");
        });

        await check("finally runs on global exit but cannot suppress it", async () =>
        {
            var result = await Execute("try {\nexit\n} finally {\nlog \"finally\"\n}\n"
                + "log \"never\"\n");
            Assert(result.Run.Status == MacroRunStatus.Completed, "exit/finally status");
            Assert(result.Host.Trace.SequenceEqual(new[] { "LOG:finally" }), "exit/finally trace");
        });

        await check("catch does not intercept host safety fault", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("try.host", "1", "boom", "host_boom",
                CommandKind.Action, 0, 0, "", (a, t) =>
                    Task.FromException<MacroValue>(new InvalidOperationException("secret-host"))));
            var compiled = Compile("try {\nhost_boom\n} catch {\nlog \"caught\"\n}"
                + " finally {\nlog \"finally\"\n}\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Faulted && run.ErrorCode == "MM2-E-HOST",
                "host fault was caught");
            Assert(host.Trace.SequenceEqual(new[] { "LOG:finally" }), "host fault catch executed");
        });

        await check("catch does not intercept execution budget", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile("try {\nrepeat 100 {\nlocal x = 1\n}\n}"
                + " catch {\nlog \"caught\"\n} finally {}\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host, stepLimit: 8);
            Assert(run.Status == MacroRunStatus.BudgetExceeded && run.ErrorCode == "MM2-E-BUDGET",
                "budget was caught");
            Assert(host.Trace.Count == 0, "budget catch produced effects");
        });

        await check("catch does not intercept cancellation", async () =>
        {
            using var cts = new CancellationTokenSource();
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("try.cancel", "1", "cancel", "cancel_try",
                CommandKind.Action, 0, 0, "", (a, t) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = Compile("try {\ncancel_try\n} catch {\nlog \"caught\"\n}"
                + " finally {}\n", registry);
            var host = new RecordingHost();
            var run = await new MacroRuntime().RunAsync(compiled, registry, host,
                cancellationToken: cts.Token);
            Assert(run.Status == MacroRunStatus.Cancelled && run.ErrorCode == "MM2-E-CANCELLED",
                "cancellation was caught");
            Assert(host.Trace.Count == 0, "cancellation catch produced effects");
        });

        await check("try catch finally preserves held input cleanup", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var compiled = Compile("keydown \"Ctrl\"\ntry {\nlocal x = number(\"bad\")\n}"
                + " catch {\nlog \"caught\"\n} finally {\nlog \"finally\"\n}\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed && host.HeldKeys.Count == 0,
                "cleanup after caught fault");
            Assert(host.Trace.SequenceEqual(new[] {
                "KEYDOWN:Ctrl", "LOG:caught", "LOG:finally", "KEYUP:Ctrl"
            }), "cleanup trace");
        });

        await check("finally capability participates in preflight before effects", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, new RecordingHost());
            var compiled = Compile("try {\nlog \"before\"\n} finally {\nkey \"F1\"\n}\n",
                registry);
            var host = new RecordingHost();
            host.CapabilitySet.Remove("keyboard");
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.CapabilityMissing, "finally capability not preflighted");
            Assert(host.Trace.Count == 0, "try effect ran before capability denial");
        });

        await check("try catch finally names remain usable by legacy actions and locals", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            foreach (string name in new[] { "try", "catch", "finally" })
            {
                string captured = name;
                registry.Register(new CommandDescriptor("legacy.control", "1", captured, captured,
                    CommandKind.Action, 1, 1, "", (a, t) =>
                    {
                        host.Trace.Add(captured.ToUpperInvariant() + ":" + a[0].AsString());
                        return Task.FromResult(MacroValue.Unit);
                    }, argumentTypes: new[] { MacroValueKind.String }));
            }
            var compiled = Compile("try \"a\"\ncatch \"b\"\nfinally \"c\"\n", registry);
            var run = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(run.Status == MacroRunStatus.Completed, "legacy control actions status");
            Assert(host.Trace.SequenceEqual(new[] { "TRY:a", "CATCH:b", "FINALLY:c" }),
                "legacy control action names were captured by syntax");

            var locals = await Execute("local try = 1\ntry = 2\n"
                + "local catch = 3\ncatch = 4\n"
                + "local finally = 5\nfinally = 6\n"
                + "log text(try + catch + finally)\n");
            Assert(locals.Run.Status == MacroRunStatus.Completed
                && locals.Host.Trace.SequenceEqual(new[] { "LOG:12" }),
                "local control-name assignments changed");
        });

        await check("try syntax requires catch or finally and exact optional catch binding", () =>
        {
            foreach (string source in new[] {
                "try {}\n",
                "try {} catch(error) {}\n",
                "try {} catch(a,b,c) {}\n",
                "try {} catch(a,) {}\n",
                "try {} finally {} catch {}\n"
            })
            {
                var result = new MacroCompiler().Compile(source, new CommandRegistry());
                Assert(!result.Success && result.Program == null,
                    "invalid try syntax compiled: " + source.Trim());
            }

            var duplicate = new MacroCompiler().Compile(
                "try {\nlocal x = number(\"bad\")\n} catch (error, error) {}\n",
                new CommandRegistry());
            Assert(!duplicate.Success && duplicate.Program == null
                && duplicate.Diagnostics.Any(d => d.Code == "MM2-E-NAME-DUP"),
                "duplicate catch bindings compiled");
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
