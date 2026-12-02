using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Automation;

/// <summary>End-to-end host catalog planning, application, and safe discovery.</summary>
internal static class ProviderCatalogPlanTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Plan previews mixed changes without invoking or altering installed providers", async () =>
        {
            var registry = new CommandRegistry();
            var effects = new List<string>();
            registry.RegisterProviders(new[] {
                new[] { Action("keep", "1", "old", "go", () => effects.Add("old")) },
                new[] { Action("retire", "4", "drop", "drop", () => effects.Add("drop")) },
                new[] { Action("untouched", "1", "stay", "stay", () => effects.Add("stay")) }
            });
            var previous = registry.Snapshot();
            var source = Compile("go\ndrop\n", registry);
            var changes = Changes(
                new[] { new[] { Action("incoming", "1", "new", "new_action", () => effects.Add("new")) } },
                new[] { new[] { Action("keep", "2", "next", "next", () => effects.Add("next")) } },
                new[] { "retire" },
                new Dictionary<string, string> { ["keep"] = "1", ["retire"] = "4" });
            Assert(registry.TryPlanChanges(previous.Revision, changes, out var plan) && plan != null,
                "preview succeeds");
            Assert(plan!.Changes.Select(x => x.ProviderId).SequenceEqual(new[] { "incoming", "keep", "retire" }),
                "stable summary order");
            Assert(plan!.Changes.Select(x => x.Kind).SequenceEqual(new[] {
                ProviderChangeKind.Added, ProviderChangeKind.Replaced, ProviderChangeKind.Removed }),
                "correct change kinds");
            Assert(plan!.Providers.Select(x => x.ProviderId).SequenceEqual(new[] { "incoming", "keep", "untouched" }),
                "catalog preview includes intended providers only");
            Assert(plan!.Changes[1].PreviousVersion == "1" && plan!.Changes[1].NextVersion == "2"
                && plan!.Changes[2].NextExports == 0, "transition versions and counts");
            Assert(registry.Snapshot().Revision == previous.Revision && effects.Count == 0,
                "preview had no effects or mutation");
            Assert((await Run(source, registry)).Status == MacroRunStatus.Completed
                && effects.SequenceEqual(new[] { "old", "drop" }), "old compiled macro runs after preview");
            effects.Clear();
            Assert(registry.TryCommitPlan(plan!), "previewed catalog commits");
            Assert(!registry.TryCommitPlan(plan!), "plan cannot be replayed after changing revision");
            Assert(registry.Snapshot().Revision != previous.Revision, "generation advanced");
            Assert(registry.Snapshot().Fingerprint == plan!.TargetFingerprint, "preview matches committed fingerprint");
            Assert((await Run(source, registry)).Status == MacroRunStatus.CatalogMismatch,
                "stale compiled program blocked");
            Assert((await Run(Compile("next\nnew_action\nstay\n", registry), registry)).Status
                == MacroRunStatus.Completed && effects.SequenceEqual(new[] { "next", "new", "stay" }),
                "committed actions execute correctly");
        });

        await check("Stale and foreign plans cannot mutate current callbacks", async () =>
        {
            var first = new CommandRegistry();
            var second = new CommandRegistry();
            int old = 0, updated = 0;
            first.Register(Action("plugin", "1", "go", "go", () => old++));
            second.Register(Action("plugin", "1", "go", "go", () => old++));
            var stale = first.Snapshot().Revision;
            var changes = Changes(replacements: new[] {
                new[] { Action("plugin", "1", "go", "go", () => updated++) } });
            Assert(first.TryPlanChanges(stale, changes, out var plan) && plan != null,
                "same-metadata new callback can be planned");
            Assert(!second.TryCommitPlan(plan!), "cross-registry plan rejected");
            first.ReplaceProvider("plugin", new[] { Action("plugin", "1", "go", "go", () => updated++) });
            Assert(first.Snapshot().Fingerprint == plan!.TargetFingerprint,
                "fingerprint alone does not protect callback identity");
            Assert(!first.TryCommitPlan(plan!), "stale same-contract plan rejected");
            Assert(!first.TryPlanChanges(stale, changes, out var rejected) && rejected == null,
                "stale preview returns no candidate");
            Assert((await Run(Compile("go\n", first), first)).Status == MacroRunStatus.Completed
                && old == 0 && updated == 1, "newer callback not overwritten");
        });

        await check("Session permits planning but refuses commit and preserves callbacks", async () =>
        {
            var registry = new CommandRegistry();
            int effects = 0;
            registry.Register(Action("old", "1", "go", "go", () => effects++));
            var compiled = Compile("go\n", registry);
            var before = registry.Snapshot();
            ProviderCatalogPlan? plan;
            using (registry.Acquire(before))
            {
                Assert(registry.TryPlanChanges(before.Revision, Changes(removals: new[] { "old" }),
                    out plan) && plan != null, "read-only planning allowed during running session");
                Invalid(() => registry.TryCommitPlan(plan!));
                Assert(registry.Snapshot().Revision == before.Revision, "session rejected mutation");
            }
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.Completed && effects == 1,
                "script remains runnable after rejected commit");
            Assert(registry.TryCommitPlan(plan!), "after lease release plan can commit");
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.CatalogMismatch,
                "unloaded export cannot execute");
        });

        await check("Invalid staged names, provider versions and missing removals never publish plans", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "3", "go", "go", () => { }));
            var before = registry.Snapshot();
            var staleVersion = Changes(removals: new[] { "p" },
                expectedVersions: new Dictionary<string, string> { ["p"] = "2" });
            Assert(!registry.TryPlanChanges(before.Revision, staleVersion, out var stale) && stale == null,
                "stale version guard is a conflict");
            var missing = Changes(removals: new[] { "missing" });
            Invalid(() => registry.TryPlanChanges(before.Revision, missing, out _));
            var collision = Changes(additions: new[] {
                new[] { Action("other", "1", "other", "go", () => { }) } });
            Invalid(() => registry.TryPlanChanges(before.Revision, collision, out _));
            Assert(registry.Snapshot().Revision == before.Revision && registry.Snapshot().Commands.Count == 1,
                "invalid plans do not change catalog");
            return Task.CompletedTask;
        });

        await check("Empty plan preserves revision and execution lease", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", "go", () => { }));
            var snapshot = registry.Snapshot();
            Assert(registry.TryPlanChanges(snapshot.Revision, Changes(), out var plan) && plan != null,
                "empty plan valid");
            Assert(plan!.Changes.Count == 0, "empty summary");
            Assert(registry.TryCommitPlan(plan!) && registry.TryCommitPlan(plan!),
                "reusable no-op does not increment revision");
            Assert(registry.Snapshot().Revision == snapshot.Revision, "no-op leaves compiled code valid");
            Assert((await Run(Compile("go\n", registry), registry)).Status == MacroRunStatus.Completed,
                "execution still succeeds");
        });

        await check("Editor inventory exposes detached metadata but no invoke delegate", () =>
        {
            var registry = new CommandRegistry();
            registry.RegisterProviders(new[] {
                new[] { Action("z", "1", "one", "z_action", () => { }, "screen") },
                new[] { Action("a", "2", "one", "a_action", () => { }, "audio") }
            });
            var snapshot = registry.Snapshot();
            var inventory = snapshot.Providers;
            Assert(inventory.Select(x => x.ProviderId).SequenceEqual(new[] { "a", "z" }), "stable ID order");
            Assert(inventory[0].ProviderVersion == "2" && inventory[0].Capabilities.SequenceEqual(new[] { "audio" }),
                "versions and capabilities recorded");
            Assert(inventory[0].Commands[0].SourceName == "a_action" && inventory[0].Commands[0].Kind == CommandKind.Action,
                "command metadata available");
            Assert(!typeof(CatalogCommandInfo).GetProperties().Any(x => x.Name == "Invoke"),
                "inspector cannot discover invocation delegates");
            registry.RemoveProvider("a");
            Assert(inventory.Count == 2 && inventory[0].ProviderId == "a",
                "snapshot does not change after unload");
            Assert(registry.Snapshot().Providers.Count == 1, "current inventory reflects unload");
            return Task.CompletedTask;
        });

        await check("Two concurrent commits against one plan have exactly one winner", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", "go", () => { }));
            var revision = registry.Snapshot().Revision;
            Assert(registry.TryPlanChanges(revision, Changes(replacements: new[] {
                new[] { Action("p", "2", "next", "next", () => { }) } }), out var plan)
                && plan != null, "plan built");
            var results = await Task.WhenAll(Task.Run(() => registry.TryCommitPlan(plan!)),
                Task.Run(() => registry.TryCommitPlan(plan!)));
            Assert(results.Count(x => x) == 1, "exactly one atomic winner");
            Assert(registry.Snapshot().Commands.Count == 1
                && registry.Snapshot().TryGet("next", out _), "winner's catalog installed once");
        });

        await check("Metadata and plan collections cannot be externally mutated", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", "go", () => { }, "audio"));
            var catalog = registry.Snapshot();
            var view = catalog.Providers;
            InvalidMutation(() => ((IList<CatalogProviderInfo>)view).Clear());
            InvalidMutation(() => ((IList<CatalogCommandInfo>)view[0].Commands).Clear());
            InvalidMutation(() => ((IList<string>)view[0].Capabilities).Clear());
            Assert(registry.TryPlanChanges(catalog.Revision, Changes(removals: new[] { "p" }),
                out var plan) && plan != null, "plan created");
            InvalidMutation(() => ((IList<ProviderChangeInfo>)plan!.Changes).Clear());
            Assert(registry.Snapshot().Commands.Count == 1 && plan!.Changes.Count == 1,
                "failed caller mutation cannot poison catalog or plan");
            return Task.CompletedTask;
        });

        await check("Automation and custom plugin share a planned catalog safely", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            int effects = 0;
            var changes = Changes(additions: new IEnumerable<CommandDescriptor>[] {
                AutomationProvider.CreateDescriptors(),
                new[] { Action("plugin", "1", "notify", "notify", () => effects++) }
            });
            Assert(registry.TryPlanChanges(registry.Snapshot().Revision, changes, out var plan) && plan != null,
                "Automation and plugin can share a preview");
            Assert(plan!.Providers.Any(x => x.ProviderId == "automation") || plan!.Providers.Count == 2,
                "providers in preview");
            Assert(registry.TryCommitPlan(plan!), "both installed in one commit");
            var compiled = Compile("key \"F1\"\nnotify\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(result.Status == MacroRunStatus.Completed && effects == 1
                && host.Trace.SequenceEqual(new[] { "KEY:F1" }), "Automation/plugin E2E");
        });
    }

    private static ProviderCatalogChanges Changes(IEnumerable<IEnumerable<CommandDescriptor>>? additions = null,
        IEnumerable<IEnumerable<CommandDescriptor>>? replacements = null,
        IEnumerable<string>? removals = null, IEnumerable<KeyValuePair<string, string>>? expectedVersions = null)
        => new ProviderCatalogChanges(additions ?? Array.Empty<CommandDescriptor[]>(),
            replacements ?? Array.Empty<CommandDescriptor[]>(), removals ?? Array.Empty<string>(), expectedVersions);

    private static CommandDescriptor Action(string provider, string version, string id, string name,
        Action callback, string capability = "") => new CommandDescriptor(provider, version, id, name,
        CommandKind.Action, 0, 0, capability, (values, token) =>
        {
            token.ThrowIfCancellationRequested();
            callback();
            return Task.FromResult(MacroValue.Unit);
        });

    private static CompiledProgram Compile(string text, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(text, registry);
        Assert(result.Success && result.Program != null, string.Join(";", result.Diagnostics));
        return result.Program!;
    }
    private static Task<MacroRunResult> Run(CompiledProgram program, CommandRegistry registry)
        => new MacroRuntime().RunAsync(program, registry, new RecordingHost());
    private static void Assert(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }
    private static void InvalidMutation(Action test)
    {
        try { test(); throw new Exception("Expected immutable metadata"); }
        catch (NotSupportedException) { }
    }
    private static void Invalid(Action test)
    {
        try { test(); throw new Exception("Expected invalid catalog operation"); }
        catch (InvalidOperationException) { }
    }
}
