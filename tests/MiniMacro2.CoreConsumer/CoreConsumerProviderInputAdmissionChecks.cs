using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Downstream Core-only hosts can unload plugins without invoking retired enumerators.</summary>
internal static class CoreConsumerProviderInputAdmissionChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        var provider = new CommandDescriptor("consumer", "1", "emit", "emit",
            CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));
        registry.Register(provider);
        var compiled = new MacroCompiler().Compile("emit\n", registry);
        Check(compiled.Success && compiled.Program != null, "Downstream provider compiles");
        var baseline = registry.Snapshot();
        var retired = new ExplodingProviderEnumerable();
        var staleVersion = false;
        try { registry.ReplaceProviderIfVersion("consumer", "0", retired); }
        catch (InvalidOperationException) { staleVersion = true; }
        Check(staleVersion && retired.Reads == 0, "Stale plugin version is rejected without touching export iterator");
        var stale = registry.Snapshot().Revision;
        registry.Register(new CommandDescriptor("extra", "1", "emit", "extra_emit",
            CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
        var retiredCatalog = new ExplodingCatalogEnumerable();
        Check(!registry.TryReplaceCatalog(stale, retiredCatalog) && retiredCatalog.Reads == 0,
            "Optimistic update cannot enumerate rejected provider batch");
        await registry.ShutdownAsync();
        bool closed = false;
        try { registry.ReplaceProvider("consumer", retired); }
        catch (RegistryShutdownException) { closed = true; }
        Check(closed && retired.Reads == 0, "Core terminal close prevents retired plugin iteration");
        Check(registry.Snapshot().Commands.Count == 2 && baseline.Commands.Count == 1,
            "Rejected transactions leave original catalog intact");
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private sealed class ExplodingProviderEnumerable : IEnumerable<CommandDescriptor>
    {
        internal int Reads;
        public IEnumerator<CommandDescriptor> GetEnumerator()
        {
            Reads++;
            throw new InvalidOperationException("Retired provider iterator invoked");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ExplodingCatalogEnumerable : IEnumerable<IEnumerable<CommandDescriptor>>
    {
        internal int Reads;
        public IEnumerator<IEnumerable<CommandDescriptor>> GetEnumerator()
        {
            Reads++;
            throw new InvalidOperationException("Stale catalog iterator invoked");
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
