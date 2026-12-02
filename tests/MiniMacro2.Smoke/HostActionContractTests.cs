using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class HostActionContractTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Action returning a number violates its unit contract", async () =>
        {
            var (result, host) = await Invoke(CommandKind.Action, MacroValue.From(12.0), "do_it\nlog \"later\"\n");
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-RESULTTYPE", "action result");
            Assert(result.ProviderId == "contract.test" && result.CommandId == "execute", "provider identity");
            Assert(result.Span != null && host.Trace.Count == 0, "located and no later effect");
        });
        await check("Action returning a string violates its unit contract", async () =>
        {
            var (result, host) = await Invoke(CommandKind.Action, MacroValue.From("unexpected"), "do_it\n");
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-RESULTTYPE", "action string");
            Assert(host.Trace.Count == 0, "no log");
        });
        await check("Action returning unit completes", async () =>
        {
            var (result, host) = await Invoke(CommandKind.Action, MacroValue.Unit, "do_it\nlog \"after\"\n");
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:after" }), "valid action");
        });
        await check("Function returning unit is rejected", async () =>
        {
            var (result, host) = await Invoke(CommandKind.Function, MacroValue.Unit, "log text(do_it())\n");
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-NOVALUE", "function unit");
            Assert(host.Trace.Count == 0, "no log");
        });
        await check("Function returning typed number completes", async () =>
        {
            var (result, host) = await Invoke(CommandKind.Function, MacroValue.From(4.0), "log text(do_it())\n");
            Assert(result.Status == MacroRunStatus.Completed && host.Trace.SequenceEqual(new[] { "LOG:4" }), "valid function");
        });
        await check("Action result violation retains nested call stack", async () =>
        {
            var source = "run Outer()\nproc Outer() {\nrun Inner()\n}\nproc Inner() {\ndo_it\n}\n";
            var (result, host) = await Invoke(CommandKind.Action, MacroValue.From(true), source);
            Assert(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-RESULTTYPE", "nested fault");
            Assert(result.CallStack.SequenceEqual(new[] { "Inner", "Outer" }), "call stack");
            Assert(host.Trace.Count == 0, "no effects");
        });
    }

    private static async Task<(MacroRunResult, RecordingHost)> Invoke(CommandKind kind, MacroValue returned, string script)
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("contract.test", "1", "execute", "do_it", kind, 0, 0, "",
            (values, token) => Task.FromResult(returned)));
        var compiled = new MacroCompiler().Compile(script, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        var host = new RecordingHost();
        return (await new MacroRuntime().RunAsync(compiled.Program!, registry, host), host);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
