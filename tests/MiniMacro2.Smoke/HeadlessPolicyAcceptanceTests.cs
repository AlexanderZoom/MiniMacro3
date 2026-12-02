using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>OPS-06: missing authorization must fail headlessly before any side effects.</summary>
internal static class HeadlessPolicyAcceptanceTests
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("OPS-06 denied provider permission blocks all prior host effects", async () =>
        {
            var registry = new CommandRegistry();
            var calls = 0;
            registry.Register(new CommandDescriptor("policy.host", "1", "restricted", "restricted_action",
                CommandKind.Action, 0, 0, "owner.secret.permission", (args, cancellation) =>
                {
                    calls++;
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = new MacroCompiler().Compile("log 'MUST-NOT-RUN'\nrestricted_action\n", registry);
            Require(compiled.Success, "policy fixture must compile");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.CapabilityMissing && calls == 0 &&
                host.Trace.Count == 0, "no automatic prompting, privilege escalation or earlier effects");
        });
        await check("OPS-06 explicit authorization executes without interactive UI", async () =>
        {
            var registry = new CommandRegistry();
            var calls = 0;
            registry.Register(new CommandDescriptor("policy.host", "1", "restricted", "restricted_action",
                CommandKind.Action, 0, 0, "owner.secret.permission", (args, cancellation) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    calls++;
                    return Task.FromResult(MacroValue.Unit);
                }));
            var compiled = new MacroCompiler().Compile("log 'authorized'\nrestricted_action\n", registry);
            Require(compiled.Success, "policy fixture must compile");
            var host = new RecordingHost();
            host.CapabilitySet.Add("owner.secret.permission");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.Status == MacroRunStatus.Completed && calls == 1 &&
                host.Trace.SequenceEqual(new[] { "LOG:authorized" }), "no dialog, exactly one callback");
        });
    }
}
