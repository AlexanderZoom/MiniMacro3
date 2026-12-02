using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>External Core-only application proves plugin capabilities and omitted-default admission.</summary>
internal static class CoreConsumerCapabilityChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        int invoked = 0;
        registry.RegisterProvider(new[]
        {
            new CommandDescriptor("consumer.secure", "1", "emit", "emit_secure",
                CommandKind.Action, 1, 1, "audio", async (host, args, token) => {
                    token.ThrowIfCancellationRequested();
                    invoked++;
                    await host.LogAsync("EMIT:" + args[0].AsString(), token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }, argumentTypes: new[] { MacroValueKind.String },
                additionalCapabilities: new[] { "network" }),
            new CommandDescriptor("consumer.secure", "1", "state", "secure_state",
                CommandKind.Function, 0, 0, "network", (args, token) =>
                    Task.FromResult(MacroValue.From(true)), resultKind: MacroValueKind.Bool)
        });
        var info = registry.Snapshot().Providers.Single();
        Require(info.Capabilities.SequenceEqual(new[] { "audio", "network" }) &&
            info.Commands.Single(c => c.SourceName == "emit_secure").Capabilities.Count == 2,
            "Core-only editor inventory exposes both capabilities");

        var host = new ExternalHost();
        var macro = Compile("log 'before'\nemit_secure 'ready'\n", registry);
        var denied = await new MacroRuntime().RunAsync(macro, registry, host);
        Require(denied.Status == MacroRunStatus.CapabilityMissing &&
            host.Events.Count == 0 && invoked == 0, "Core-only denied without second grant");
        host.Grants.Add("network");
        var allowed = await new MacroRuntime().RunAsync(macro, registry, host);
        Require(allowed.Status == MacroRunStatus.Completed && invoked == 1 &&
            host.Events.SequenceEqual(new[] { "LOG:before", "EMIT:ready" }),
            "Core-only plugin invoked with both grants");

        var entry = Compile("macro Entry(x = true) { if x { emit_secure 'entry' } }\n", registry);
        host.Grants.Remove("network");
        int before = host.Events.Count;
        var deniedEntry = await new MacroRuntime().RunAsync(entry, registry, host,
            entryName: "Entry", entryArguments: new[] { MacroValue.From(true) });
        Require(deniedEntry.Status == MacroRunStatus.CapabilityMissing && host.Events.Count == before,
            "selected entry requires every provider capability before side effects");
        host.Grants.Add("network");
        var allowedEntry = await new MacroRuntime().RunAsync(entry, registry, host,
            entryName: "Entry", entryArguments: new[] { MacroValue.From(true) });
        Require(allowedEntry.Status == MacroRunStatus.Completed && host.Events.Count == before + 1 &&
            host.Events.Last() == "EMIT:entry", "entry execution with full permission set");
        var defaultEntry = await new MacroRuntime().RunAsync(entry, registry, host, entryName: "Entry");
        Require(defaultEntry.Status == MacroRunStatus.Completed && host.Events.Last() == "EMIT:entry",
            "literal parameter default remains compatible");
        Require(host.CleanupCount == 3, "cleanup runs for each executed session");
    }

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compilation = new MacroCompiler().Compile(source, registry);
        Require(compilation.Success && compilation.Program != null,
            "Core-only compile: " + string.Join(";", compilation.Diagnostics));
        return compilation.Program!;
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private sealed class ExternalHost : IExecutionHost, IExecutionCleanup
    {
        internal readonly List<string> Events = new List<string>();
        internal readonly HashSet<string> Grants = new HashSet<string>(StringComparer.Ordinal) { "audio" };
        internal int CleanupCount;
        public IReadOnlyCollection<string> Capabilities => Grants;
        public Task WaitAsync(TimeSpan duration, CancellationToken token)
            => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Events.Add(message.StartsWith("EMIT:", StringComparison.Ordinal) ? message : "LOG:" + message);
            return Task.CompletedTask;
        }
        public Task CleanupAsync(CancellationToken token)
        {
            CleanupCount++;
            return Task.CompletedTask;
        }
    }
}
