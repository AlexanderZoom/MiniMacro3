using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Separate Core-only consumer exercises the same public compiled program across entries.</summary>
internal static class CoreConsumerCompiledDispatchChecks
{
    internal static async Task RunAsync()
    {
        var registry = new CommandRegistry();
        registry.RegisterProviders(new[]
        {
            new[] { Action("audio_ping", "audio", "consumer-audio", "1") },
            new[] { Action("other_ping", "other", "consumer-other", "1") }
        });
        var compiled = new MacroCompiler().Compile(
            "macro Audio() { audio_ping\nlog 'A' }\n" +
            "macro Other() { other_ping\nlog 'B' }\n", registry);
        Require(compiled.Success && compiled.Program != null, "independent consumer compiles two entries");
        var runtime = new MacroRuntime();
        var events = new List<string>();
        var host = new ConsumerHost(events);
        var audio = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Audio");
        Require(audio.Status == MacroRunStatus.Completed && events.SequenceEqual(new[] { "LOG:A" }),
            "consumer entry-specific capability accepted");
        var otherDenied = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Other");
        Require(otherDenied.Status == MacroRunStatus.CapabilityMissing && events.Count == 1,
            "cached requirements never permit unauthorized second entry");
        host.CapabilitySet.Add("other");
        var otherAllowed = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Other");
        Require(otherAllowed.Status == MacroRunStatus.Completed && events.SequenceEqual(
            new[] { "LOG:A", "LOG:B" }), "live host permission checked after previous denial");
        host.CapabilitySet.Remove("audio");
        var oldEntryDenied = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Audio");
        Require(oldEntryDenied.Status == MacroRunStatus.CapabilityMissing && events.Count == 2,
            "cache never preserves stale host permissions");

        registry.ReplaceProvider("consumer-other", new[] {
            Action("other_ping", "other", "consumer-other", "2") });
        var stale = await runtime.RunAsync(compiled.Program!, registry, host, entryName: "Other");
        Require(stale.Status == MacroRunStatus.CatalogMismatch && events.Count == 2,
            "cached compiled program cannot skip generation invalidation");

        var latest = new MacroCompiler().Compile(
            "macro Other() { other_ping\nlog 'new' }\n", registry);
        Require(latest.Success, "updated catalog compiles in separate consumer");
        var current = await runtime.RunAsync(latest.Program!, registry, host, entryName: "Other");
        Require(current.Status == MacroRunStatus.Completed && events.Last() == "LOG:new",
            "updated compiled program executes with current catalog");

        var shared = latest.Program!;
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 16).Select(async _ =>
        {
            var trace = new List<string>();
            var isolatedHost = new ConsumerHost(trace);
            isolatedHost.CapabilitySet.Add("other");
            var result = await runtime.RunAsync(shared, registry, isolatedHost, entryName: "Other");
            Require(result.Status == MacroRunStatus.Completed && trace.SequenceEqual(new[] { "LOG:new" }),
                "thread-safe cache with independent physical hosts");
            return result.RunId;
        }));
        Require(concurrent.Distinct().Count() == concurrent.Length,
            "independent consumer concurrent runs retain distinct IDs");
    }

    private static CommandDescriptor Action(string name, string capability,
        string provider, string version) => new CommandDescriptor(provider, version,
            name, name, CommandKind.Action, 0, 0, capability,
            (args, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(MacroValue.Unit);
            });

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
