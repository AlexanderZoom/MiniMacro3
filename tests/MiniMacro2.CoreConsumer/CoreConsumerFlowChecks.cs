using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent public-API proof of literal flow and capability admission.</summary>
internal static class CoreConsumerFlowChecks
{
    internal static async Task RunAsync()
    {
        int predicateCalls = 0;
        int deniedCalls = 0;
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("consumer.flow", "1", "restricted", "restricted",
            CommandKind.Action, 0, 0, "unavailable", (args, token) =>
            {
                deniedCalls++;
                return Task.FromResult(MacroValue.Unit);
            }));
        registry.Register(new CommandDescriptor("consumer.flow", "1", "probe", "probe",
            CommandKind.Function, 0, 0, "audio", (args, token) =>
            {
                predicateCalls++;
                return Task.FromResult(MacroValue.From(false));
            }, resultKind: MacroValueKind.Bool));
        registry.Register(new CommandDescriptor("consumer.flow", "1", "guard", "guard",
            CommandKind.Function, 0, 0, "unavailable", (args, token) =>
            {
                deniedCalls++;
                return Task.FromResult(MacroValue.From(true));
            }, resultKind: MacroValueKind.Bool));

        var events = new List<string>();
        var host = new ConsumerHost(events);
        var allowed = new MacroCompiler().Compile(
            "if 2 < 3 and not false { log \"yes\" } else { restricted }\n"
            + "repeat 4 - 4 { restricted }\nfor i in 2 + 2..3 { restricted }\n"
            + "if probe() and false { restricted }\n", registry);
        Require(allowed.Success, "constant-flow consumer compilation");
        var completed = await new MacroRuntime().RunAsync(allowed.Program!, registry, host);
        Require(completed.Status == MacroRunStatus.Completed && predicateCalls == 1
            && deniedCalls == 0 && events.SequenceEqual(new[] { "LOG:yes" }),
            "constant-flow CoreConsumer runtime and exact predicate effects");

        var denied = new MacroCompiler().Compile(
            "log \"MUST-NOT-LOG\"\nif guard() and false { restricted }\n", registry);
        Require(denied.Success, "guarded consumer compilation");
        var rejected = await new MacroRuntime().RunAsync(denied.Program!, registry, host);
        Require(rejected.Status == MacroRunStatus.CapabilityMissing && rejected.CommandId == "guard"
            && deniedCalls == 0 && events.Count == 1,
            "capability in evaluated left operand cannot be optimized away");

        var unknown = new MacroCompiler().Compile(
            "if 1 < 2 { log \"ok\" } else { missing_plugin }\n", registry);
        Require(!unknown.Success && unknown.Diagnostics.Any(d => d.Code == "MM2-E-UNKNOWN-COMMAND"),
            "dead branch still requires static plugin binding");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
