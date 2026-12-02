using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Automation;

internal static class RuntimeSafetyTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Cancellation before entry prevents all effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"should-not-run\"\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && host.Trace.Count == 0, "pre-cancelled");
        });
        await check("Cancellation during nested provider call blocks later effects", async () =>
        {
            var registry = new CommandRegistry();
            using var cts = new CancellationTokenSource();
            registry.Register(new CommandDescriptor("mock", "1", "cancel", "cancel_now",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = new MacroCompiler().Compile("run Inner()\nproc Inner() {\ncancel_now\nlog \"bad\"\n}\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && host.Trace.Count == 0, "cancelled nested call");
        });
        await check("Cancelled plugin function cannot return successful value", async () =>
        {
            var registry = new CommandRegistry();
            using var cts = new CancellationTokenSource();
            registry.Register(new CommandDescriptor("mock", "1", "cancel", "cancel_predicate",
                CommandKind.Function, 0, 0, "", (args, token) =>
                {
                    cts.Cancel();
                    return Task.FromResult(MacroValue.From(true));
                }, resultKind: MacroValueKind.Bool));
            var compiled = new MacroCompiler().Compile("if cancel_predicate() {\nlog \"bad\"\n}\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
                cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && host.Trace.Count == 0, "cancelled function");
        });
        await check("Step budget stops infinite loop without host effects", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("while true {\nlocal x = 1\n}\nlog \"bad\"\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, stepLimit: 32);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.ErrorCode == "MM2-E-BUDGET", "budget");
            Assert(host.Trace.Count == 0, "no effects after budget");
        });
        await check("Step budget in recursive procedure is controlled", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("run Recursive()\nproc Recursive() {\nrun Recursive()\n}\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost(), stepLimit: 20);
            Assert(result.Status == MacroRunStatus.BudgetExceeded && result.CallStack.Count > 0, "recursive budget stack");
        });
        await check("Pre-cancelled run precedes stale catalog and denied capability", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log \"bad\"\n", registry);
            Assert(compiled.Success, "compile");
            registry.Register(new CommandDescriptor("test", "1", "action", "unrelated_action",
                CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && host.Trace.Count == 0, "cancel precedence");
        });
        await check("Active provider cannot unload and releases after completed session", async () =>
        {
            var registry = new CommandRegistry();
            bool unloadBlocked = false;
            registry.Register(new CommandDescriptor("mock", "1", "ping", "plugin_ping",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    try { registry.RemoveProvider("mock"); }
                    catch (InvalidOperationException) { unloadBlocked = true; }
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = new MacroCompiler().Compile("plugin_ping\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && unloadBlocked, "unload deferred");
            registry.RemoveProvider("mock");
            var stale = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(stale.Status == MacroRunStatus.CatalogMismatch, "old compiled catalog invalidated");
        });
        await check("Provider exception is faulted with safe provider identity", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("mock", "1", "explode", "plugin_explode",
                CommandKind.Action, 0, 0, "", (args, token) =>
                    throw new InvalidOperationException("secret argument value")));
            var compiled = new MacroCompiler().Compile("plugin_explode\nlog \"bad\"\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST", "fault code");
            Assert(result.ProviderId == "mock" && result.CommandId == "explode" && result.Span != null, "fault metadata");
            Assert(!result.ErrorMessage.Contains("secret") && host.Trace.Count == 0, "no secrets or later effects");
        });
        await check("Two concurrent sessions keep independent locals", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("local x = 0\nrepeat 3 {\nx = x + 1\n}\nlog text(x)\n", registry);
            Assert(compiled.Success, "compile");
            var hostA = new RecordingHost();
            var hostB = new RecordingHost();
            var runtime = new MacroRuntime();
            var results = await Task.WhenAll(
                runtime.RunAsync(compiled.Program!, registry, hostA),
                runtime.RunAsync(compiled.Program!, registry, hostB));
            Assert(results.All(r => r.Status == MacroRunStatus.Completed), "both completed");
            Assert(hostA.Trace.SequenceEqual(new[] { "LOG:3" }) &&
                hostB.Trace.SequenceEqual(new[] { "LOG:3" }), "isolated locals");
        });
        await check("Cleanup releases held key after provider failure", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            registry.Register(new CommandDescriptor("mock", "1", "fail", "fail_after_key",
                CommandKind.Action, 0, 0, "", (args, token) =>
                    throw new InvalidOperationException("plugin failure")));
            var compiled = new MacroCompiler().Compile("keydown \"F1\"\nfail_after_key\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Assert(result.Status == MacroRunStatus.Faulted, "fault status");
            Assert(host.HeldKeys.Count == 0, "no held keys after fault");
        });
        await check("Provider throws after cancellation is Cancelled", async () =>
        {
            var registry = new CommandRegistry();
            using var cts = new CancellationTokenSource();
            registry.Register(new CommandDescriptor("cancel", "1", "fail", "cancel_then_throw",
                CommandKind.Action, 0, 0, "", (args, token) =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("sensitive provider error");
                }));
            var compiled = new MacroCompiler().Compile("cancel_then_throw\nlog \"unreachable\"\n", registry);
            Assert(compiled.Success, "compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel status");
            Assert(host.Trace.Count == 0, "no subsequent effects");
        });
        await check("Host capability getter failure is controlled", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("p", "1", "a", "need_cap",
                CommandKind.Action, 0, 0, "secret-cap", (args, token) => Task.FromResult(MacroValue.Unit)));
            var compiled = new MacroCompiler().Compile("need_cap\n", registry);
            Assert(compiled.Success, "compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new ThrowingCapabilityHost());
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-PREFLIGHT", "controlled preflight");
            Assert(result.ProviderId == "p" && result.CommandId == "a" && result.Span?.Line == 1,
                "preflight preserves provider identity and source span");
            Assert(!result.ErrorMessage.Contains("secret"), "safe message");
        });
        await check("Preflight cancellation precedes capability failure", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("p", "1", "a", "need_cap",
                CommandKind.Action, 0, 0, "required", (args, token) => Task.FromResult(MacroValue.Unit)));
            var compiled = new MacroCompiler().Compile("need_cap\n", registry);
            Assert(compiled.Success, "compile");
            using var cts = new CancellationTokenSource();
            var host = new CancellingCapabilityHost(cts);
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host, cancellationToken: cts.Token);
            Assert(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED", "cancel wins");
        });
    }
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
