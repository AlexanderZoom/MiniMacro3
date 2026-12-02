using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Automation;

/// <summary>Optimistic host plugin reconciliation: atomicity, revisions, and executable effects.</summary>
internal static class CatalogRevisionTransactionTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Mixed catalog transaction adds/replaces/removes in one generation", async () =>
        {
            var registry = new CommandRegistry();
            var effects = new List<string>();
            registry.RegisterProviders(new[] {
                new[] { Action("keep", "1", "keep_old", () => effects.Add("OLD")) },
                new[] { Action("retire", "1", "retired", () => effects.Add("RETIRED")) },
                new[] { Action("untouched", "1", "unchanged", () => effects.Add("STABLE")) }
            });
            var old = Compile("keep_old\nretired\n", registry);
            var revision = registry.Snapshot().Revision;
            var changes = Changes(
                additions: new[] { new[] { Action("added", "1", "new_action", () => effects.Add("ADDED")) } },
                replacements: new[] { new[] { Action("keep", "2", "keep_new", () => effects.Add("NEW")) } },
                removals: new[] { "retire" });
            Assert(registry.TryApplyChanges(revision, changes), "mixed transaction committed");
            Assert(registry.Snapshot().Revision != revision, "revision changed once");
            Assert(registry.Snapshot().Commands.Count == 3, "three providers remain");
            Assert((await Run(old, registry)).Status == MacroRunStatus.CatalogMismatch, "old compiled snapshot rejected");
            Assert((await Run(Compile("keep_new\nnew_action\nunchanged\n", registry), registry)).Status
                == MacroRunStatus.Completed, "fresh program runs");
            Assert(effects.SequenceEqual(new[] { "NEW", "ADDED", "STABLE" }), "exact effects and order");
        });

        await check("Stale mixed transaction does not overwrite a newer callback", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0, newCalls = 0;
            registry.Register(Action("p", "1", "go", () => oldCalls++));
            var stale = registry.Snapshot().Revision;
            var original = Compile("go\n", registry);
            registry.ReplaceProvider("p", new[] { Action("p", "1", "go", () => newCalls++) });
            Assert(!registry.TryApplyChanges(stale, Changes(removals: new[] { "p" })),
                "stale unload rejected even with identical fingerprint");
            Assert(registry.Snapshot().Revision != stale, "revision changed for same-metadata callback");
            Assert((await Run(original, registry)).Status == MacroRunStatus.CatalogMismatch,
                "old callback not invoked");
            Assert((await Run(Compile("go\n", registry), registry)).Status == MacroRunStatus.Completed
                && oldCalls == 0 && newCalls == 1, "new callback retained");
        });

        await check("Foreign and default revisions cannot mutate a registry", () =>
        {
            var a = new CommandRegistry();
            var b = new CommandRegistry();
            a.Register(Action("p", "1", "go", () => { }));
            b.Register(Action("p", "1", "go", () => { }));
            var changes = Changes(removals: new[] { "p" });
            Assert(!b.TryApplyChanges(a.Snapshot().Revision, changes), "foreign revision refused");
            Assert(!a.TryApplyChanges(default, changes), "default revision refused");
            Assert(a.Snapshot().Commands.Count == 1 && b.Snapshot().Commands.Count == 1,
                "neither catalog changed");
            return Task.CompletedTask;
        });

        await check("Empty transaction is a no-op and keeps compiled scripts runnable", async () =>
        {
            var registry = new CommandRegistry();
            int count = 0;
            registry.Register(Action("p", "1", "go", () => count++));
            var revision = registry.Snapshot().Revision;
            var compiled = Compile("go\n", registry);
            Assert(registry.TryApplyChanges(revision, Changes()), "empty transaction accepted");
            Assert(registry.Snapshot().Revision == revision, "empty transaction did not bump generation");
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.Completed && count == 1,
                "previous compilation remains runnable");
        });

        await check("Rejected name collision rolls back all mixed changes", async () =>
        {
            var registry = new CommandRegistry();
            int count = 0;
            registry.Register(Action("old", "1", "go", () => count++));
            var revision = registry.Snapshot().Revision;
            var compiled = Compile("go\n", registry);
            Invalid(() => registry.TryApplyChanges(revision, Changes(
                additions: new[] { new[] { Action("new", "1", "go", () => { }) } },
                removals: new[] { "missing" })));
            Assert(registry.Snapshot().Revision == revision, "invalid removal no generation bump");
            Invalid(() => registry.TryApplyChanges(revision, Changes(
                additions: new[] { new[] { Action("new", "1", "go", () => { }) } })));
            Assert(registry.Snapshot().Revision == revision, "name collision no generation bump");
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.Completed && count == 1,
                "original callback remains executable");
        });

        await check("Mixed transaction rejects provider overlaps and missing replacements", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", () => { }));
            var rev = registry.Snapshot().Revision;
            Argument(() => Changes(additions: new[] { new[] { Action("p", "2", "x", () => { }) } },
                removals: new[] { "p" }));
            Argument(() => Changes(additions: new[] { new[] { Action("p", "2", "x", () => { }) } },
                replacements: new[] { new[] { Action("p", "3", "y", () => { }) } }));
            Invalid(() => registry.TryApplyChanges(rev, Changes(
                additions: new[] { new[] { Action("p", "2", "x", () => { }) } })));
            Invalid(() => registry.TryApplyChanges(rev, Changes(
                replacements: new[] { new[] { Action("absent", "2", "x", () => { }) } })));
            Assert(registry.Snapshot().Revision == rev, "invalid operations never committed");
            return Task.CompletedTask;
        });

        await check("Staging is detached from caller arrays and enforces combined limit", async () =>
        {
            var registry = new CommandRegistry();
            int a = 0, b = 0;
            var exports = new[] { Action("p", "1", "go", () => a++) };
            var providers = new[] { exports };
            var changes = Changes(additions: providers);
            exports[0] = Action("q", "1", "changed", () => b++);
            providers[0] = new[] { Action("q", "1", "other", () => b++) };
            Assert(registry.TryApplyChanges(registry.Snapshot().Revision, changes), "snapshotted plan applied");
            Assert((await Run(Compile("go\n", registry), registry)).Status == MacroRunStatus.Completed
                && a == 1 && b == 0, "original export snapshot used");
            var largeA = Enumerable.Range(0, 2100).Select(i => Action("a", "1", "a_" + i, () => { })).ToArray();
            var largeB = Enumerable.Range(0, 2100).Select(i => Action("b", "1", "b_" + i, () => { })).ToArray();
            Argument(() => Changes(additions: new[] { largeA }, replacements: new[] { largeB }));
            Argument(() => Changes(removals: new[] { "p", "p" }));
            Assert(registry.Snapshot().Commands.Count == 1, "rejected staging did not mutate registry");
        });

        await check("Active session prevents mixed and guarded full-catalog changes", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", () => { }));
            var revision = registry.Snapshot().Revision;
            using (registry.Acquire(registry.Snapshot()))
            {
                Invalid(() => registry.TryApplyChanges(revision, Changes(removals: new[] { "p" })));
                Invalid(() => registry.TryReplaceCatalog(revision, Array.Empty<CommandDescriptor[]>()));
            }
            Assert(registry.Snapshot().Revision == revision, "lease refusal did not change catalog");
            return Task.CompletedTask;
        });

        await check("Concurrent hosts with one revision cannot both commit", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", () => { }));
            var revision = registry.Snapshot().Revision;
            var first = Changes(replacements: new[] { new[] { Action("p", "2", "first", () => { }) } });
            var second = Changes(replacements: new[] { new[] { Action("p", "3", "second", () => { }) } });
            var results = await Task.WhenAll(Task.Run(() => registry.TryApplyChanges(revision, first)),
                Task.Run(() => registry.TryApplyChanges(revision, second)));
            Assert(results.Count(x => x) == 1, "exactly one competing transaction wins");
            Assert(registry.Snapshot().Commands.Count == 1, "single export remains");
            Assert(registry.Snapshot().TryGet("first", out _) != registry.Snapshot().TryGet("second", out _),
                "only one winner published");
        });

        await check("Guarded full reload rejects stale host and invalidates old callback", async () =>
        {
            var registry = new CommandRegistry();
            int old = 0, current = 0;
            registry.Register(Action("p", "1", "go", () => old++));
            var original = Compile("go\n", registry);
            var revision = registry.Snapshot().Revision;
            var next = new[] { new[] { Action("p", "1", "go", () => current++) } };
            Assert(registry.TryReplaceCatalog(revision, next), "reload committed");
            var after = registry.Snapshot().Revision;
            Assert(!registry.TryReplaceCatalog(revision, Array.Empty<CommandDescriptor[]>()),
                "stale full unload rejected");
            Assert(registry.Snapshot().Revision == after, "stale reload did not advance revision");
            Assert((await Run(original, registry)).Status == MacroRunStatus.CatalogMismatch,
                "old script rejected");
            Assert((await Run(Compile("go\n", registry), registry)).Status == MacroRunStatus.Completed
                && old == 0 && current == 1, "new callback used");
        });

        await check("Large multi-provider catalog uses bounded atomic indexes", async () =>
        {
            var registry = new CommandRegistry();
            int count = 0;
            var providers = Enumerable.Range(0, 1800)
                .Select(i => new[] { Action("provider_" + i, "1", "action_" + i, () => count++) })
                .ToArray();
            registry.RegisterProviders(providers);
            Assert(registry.Snapshot().Commands.Count == 1800, "all provider exports installed");
            var revision = registry.Snapshot().Revision;
            var program = Compile("action_0\naction_1799\n", registry);
            Assert((await Run(program, registry)).Status == MacroRunStatus.Completed && count == 2,
                "first and last providers executable");
            Invalid(() => registry.TryApplyChanges(revision, Changes(
                additions: new[] { new[] { Action("another", "1", "action_1799", () => { }) } })));
            Assert(registry.Snapshot().Revision == revision, "bulk index collision rolled back");
        });

        await check("Mixed transaction version guards reject delayed updates atomically", async () =>
        {
            var registry = new CommandRegistry();
            int original = 0, updated = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("keep", "2", "go", () => original++) },
                new[] { Action("retire", "5", "old", () => original++) }
            });
            var compiled = Compile("go\nold\n", registry);
            var revision = registry.Snapshot().Revision;
            var stale = Changes(
                additions: new[] { new[] { Action("arrive", "1", "added", () => updated++) } },
                replacements: new[] { new[] { Action("keep", "3", "next", () => updated++) } },
                removals: new[] { "retire" },
                expectedVersions: new Dictionary<string, string> { ["keep"] = "1", ["retire"] = "5" });
            Assert(!registry.TryApplyChanges(revision, stale), "stale provider version refused");
            Assert(registry.Snapshot().Revision == revision, "version conflict preserves revision");
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.Completed && original == 2,
                "version conflict preserves callbacks and compiled program");
            var valid = Changes(
                additions: new[] { new[] { Action("arrive", "1", "added", () => updated++) } },
                replacements: new[] { new[] { Action("keep", "3", "next", () => updated++) } },
                removals: new[] { "retire" },
                expectedVersions: new Dictionary<string, string> { ["keep"] = "2", ["retire"] = "5" });
            Assert(registry.TryApplyChanges(revision, valid), "guarded transaction committed");
            Assert((await Run(compiled, registry)).Status == MacroRunStatus.CatalogMismatch,
                "successful guarded transaction invalidates compilation");
            Assert((await Run(Compile("next\nadded\n", registry), registry)).Status == MacroRunStatus.Completed
                && updated == 2, "new callbacks executable");
        });

        await check("Version guard validation and missing provider preserve catalog", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", () => { }));
            var revision = registry.Snapshot().Revision;
            Argument(() => Changes(removals: new[] { "p" }, expectedVersions:
                new[] { new KeyValuePair<string, string>("p", "1"), new KeyValuePair<string, string>("p", "1") }));
            Argument(() => Changes(expectedVersions: new Dictionary<string, string> { ["p"] = "1" }));
            Argument(() => Changes(removals: new[] { "p" }, expectedVersions:
                new Dictionary<string, string> { ["p"] = "" }));
            Assert(!registry.TryApplyChanges(revision, Changes(removals: new[] { "missing" },
                expectedVersions: new Dictionary<string, string> { ["missing"] = "1" })),
                "missing guarded provider is a conflict");
            Assert(registry.Snapshot().Revision == revision && registry.Snapshot().Commands.Count == 1,
                "failed guards preserve catalog");
            return Task.CompletedTask;
        });

        await check("Automation and plugin reconcile through one guarded transaction", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            int plugin = 0;
            var revision = registry.Snapshot().Revision;
            var changes = Changes(additions: new IEnumerable<CommandDescriptor>[] {
                AutomationProvider.CreateDescriptors(),
                new[] { Action("plugin", "1", "notify", () => plugin++) }
            });
            Assert(registry.TryApplyChanges(revision, changes), "host installed both providers");
            var program = Compile("key \"F1\"\nnotify\n", registry);
            Assert((await new MacroRuntime().RunAsync(program, registry, host)).Status == MacroRunStatus.Completed,
                "mixed Automation and plugin E2E");
            Assert(plugin == 1 && host.Trace.Contains("KEY:F1"), "both callbacks invoked");
            var stale = revision;
            revision = registry.Snapshot().Revision;
            Assert(!registry.TryApplyChanges(stale, Changes(removals: new[] { "plugin" })),
                "stale removal rejected");
            Assert(registry.TryApplyChanges(revision, Changes(removals: new[] { "plugin" })),
                "current removal committed");
            Assert((await new MacroRuntime().RunAsync(program, registry, host)).Status
                == MacroRunStatus.CatalogMismatch, "old compiled program rejected before effects");
        });
    }

    private static ProviderCatalogChanges Changes(
        IEnumerable<IEnumerable<CommandDescriptor>>? additions = null,
        IEnumerable<IEnumerable<CommandDescriptor>>? replacements = null,
        IEnumerable<string>? removals = null,
        IEnumerable<KeyValuePair<string, string>>? expectedVersions = null)
        => new ProviderCatalogChanges(additions ?? Array.Empty<CommandDescriptor[]>(),
            replacements ?? Array.Empty<CommandDescriptor[]>(), removals ?? Array.Empty<string>(), expectedVersions);

    private static CommandDescriptor Action(string provider, string version, string name, Action effect)
        => new CommandDescriptor(provider, version, name, name, CommandKind.Action, 0, 0, "",
            (args, token) =>
            {
                token.ThrowIfCancellationRequested(); effect();
                return Task.FromResult(MacroValue.Unit);
            });

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Assert(result.Success, "compile: " + string.Join(";", result.Diagnostics));
        return result.Program!;
    }

    private static Task<MacroRunResult> Run(CompiledProgram program, CommandRegistry registry)
        => new MacroRuntime().RunAsync(program, registry, new RecordingHost());

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    private static void Invalid(Action operation)
    {
        try { operation(); throw new Exception("Expected InvalidOperationException"); }
        catch (InvalidOperationException) { }
    }
    private static void Argument(Action operation)
    {
        try { operation(); throw new Exception("Expected ArgumentException"); }
        catch (ArgumentException) { }
    }
}
