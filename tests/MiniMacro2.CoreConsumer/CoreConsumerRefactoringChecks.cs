using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Core.Runtime;

internal static class CoreConsumerRefactoringChecks
{
    internal static async Task RunAsync()
    {
        var observed = new List<string>();
        CommandRegistry Catalog(string actionName)
        {
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("consumer.plugin", "1", "signal", actionName,
                CommandKind.Action, 1, 1, "", (args, token) =>
                {
                    observed.Add(args[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }));
            return registry;
        }
        var oldCatalog = Catalog("signal_old");
        var newCatalog = Catalog("signal_new");
        string original = "signal_old 'old'\n# signal_old\nsignal_old 'new'\n";
        var renamed = ExternalCommandRenamer.Propose(original, oldCatalog, newCatalog,
            "consumer.plugin", "signal", CommandKind.Action);
        if (!renamed.Success || renamed.Replacements != 2 ||
            renamed.Source != "signal_new 'old'\n# signal_old\nsignal_new 'new'\n")
            throw new InvalidOperationException("Public Core-only stable ID refactor failed");
        var result = await new MacroRuntime().RunAsync(renamed.Compilation!.Program!, newCatalog,
            new ConsumerHost(observed));
        if (result.Status != MacroRunStatus.Completed || !observed.SequenceEqual(new[] { "old", "new" }))
            throw new InvalidOperationException("Public Core-only refactored macro E2E failed");
        var rejection = ExternalCommandRenamer.Propose(original, oldCatalog, Catalog("signal_old"),
            "consumer.plugin", "signal", CommandKind.Action);
        if (rejection.Success || rejection.Source != null)
            throw new InvalidOperationException("Public Core-only unchanged rename wrongly committed");
        Console.WriteLine("CoreConsumer external stable-ID refactoring and atomic recompile PASS");
    }
}
