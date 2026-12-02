using MiniMacro2.Core.Hosting;
using MiniMacro2.Automation;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Host-controlled plugin reload/unload is atomic across the entire catalog.</summary>
internal static class ProviderCatalogReconciliationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Version-guarded unload rejects stale host requests", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.Register(Action("plugin", "2", "go", "go", () => calls++));
            var compiled = Compile("go\n", registry);
            Invalid(() => registry.RemoveProviderIfVersion("plugin", "1"));
            Invalid(() => registry.RemoveProviderIfVersion("missing", "2"));
            Argument(() => registry.RemoveProviderIfVersion("", "2"));
            Argument(() => registry.RemoveProviderIfVersion("plugin", ""));
            var retained = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(retained.Status == MacroRunStatus.Completed && calls == 1, "stale unload did not mutate catalog");
            registry.RemoveProviderIfVersion("plugin", "2");
            var stale = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(stale.Status == MacroRunStatus.CatalogMismatch, "successful unload invalidates compiled program");
        });
        await check("Version-guarded upgrade is atomic and rejects delayed updates", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0, newCalls = 0;
            registry.Register(Action("plugin", "2", "go", "go", () => oldCalls++));
            var original = Compile("go\n", registry);
            Invalid(() => registry.ReplaceProviderIfVersion("plugin", "1", new[] {
                Action("plugin", "3", "next", "next", () => newCalls++) }));
            Invalid(() => registry.ReplaceProviderIfVersion("missing", "2", new[] {
                Action("missing", "3", "next", "next", () => newCalls++) }));
            Argument(() => registry.ReplaceProviderIfVersion("plugin", "2", new[] {
                Action("wrong", "3", "next", "next", () => newCalls++) }));
            Argument(() => registry.ReplaceProviderIfVersion("plugin", "", new[] {
                Action("plugin", "3", "next", "next", () => newCalls++) }));
            Assert((await new MacroRuntime().RunAsync(original, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && oldCalls == 1, "rejected updates preserve old program");
            using (registry.Acquire(registry.Snapshot()))
                Invalid(() => registry.ReplaceProviderIfVersion("plugin", "2", new[] {
                    Action("plugin", "3", "next", "next", () => newCalls++) }));
            registry.ReplaceProviderIfVersion("plugin", "2", new[] {
                Action("plugin", "3", "next", "next", () => newCalls++) });
            Assert((await new MacroRuntime().RunAsync(original, registry, new RecordingHost())).Status
                == MacroRunStatus.CatalogMismatch, "successful upgrade invalidates old compilation");
            Assert((await new MacroRuntime().RunAsync(Compile("next\n", registry), registry,
                new RecordingHost())).Status == MacroRunStatus.Completed && newCalls == 1,
                "upgraded command executes");
        });
        await check("Catalog reload atomically upgrades, adds and removes providers", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0, newCalls = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("keep", "1", "old", "old_action", () => oldCalls++) },
                new[] { Action("retire", "1", "old", "retired_action", () => oldCalls++) }
            });
            var stale = Compile("old_action\nretired_action\n", registry);
            registry.ReplaceCatalog(new[] {
                new[] { Action("keep", "2", "new", "new_action", () => newCalls++) },
                new[] { Action("arrive", "1", "new", "added_action", () => newCalls++) }
            });
            var catalog = registry.Snapshot();
            Assert(catalog.Commands.Count == 2 && !catalog.TryGet("retired_action", out _)
                && !catalog.TryGet("old_action", out _), "removed exports absent");
            var old = await new MacroRuntime().RunAsync(stale, registry, new RecordingHost());
            Assert(old.Status == MacroRunStatus.CatalogMismatch && oldCalls == 0, "stale script rejected");
            var fresh = await new MacroRuntime().RunAsync(
                Compile("new_action\nadded_action\n", registry), registry, new RecordingHost());
            Assert(fresh.Status == MacroRunStatus.Completed && newCalls == 2, "new providers execute");
        });
        await check("Failed catalog reload leaves old callbacks and generation intact", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0;
            registry.Register(Action("old", "1", "go", "go", () => oldCalls++));
            var prior = registry.Snapshot();
            var compiled = Compile("go\n", registry);
            Invalid(() => registry.ReplaceCatalog(new[] {
                new[] { Action("one", "1", "x", "same", () => { }) },
                new[] { Action("two", "1", "y", "same", () => { }) }
            }));
            Assert(registry.Snapshot().Fingerprint == prior.Fingerprint
                && !registry.Snapshot().TryGet("same", out _), "no partial reload");
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && oldCalls == 1, "old snapshot runnable");
        });
        await check("Reload rejects duplicate providers, stable IDs and invalid batches", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("existing", "1", "go", "go", () => { }));
            string before = registry.Snapshot().Fingerprint;
            Argument(() => registry.ReplaceCatalog(new[] {
                new[] { Action("p", "1", "a", "a", () => { }) },
                new[] { Action("p", "1", "b", "b", () => { }) }
            }));
            Invalid(() => registry.ReplaceCatalog(new[] {
                new[] {
                    Action("p", "1", "same", "a", () => { }),
                    Action("p", "1", "same", "b", () => { })
                }
            }));
            Argument(() => registry.ReplaceCatalog(new[] { Array.Empty<CommandDescriptor>() }));
            Argument(() => registry.ReplaceCatalog(null!));
            Assert(registry.Snapshot().Fingerprint == before, "bad reload has no effects");
            return Task.CompletedTask;
        });
        await check("Multi-provider staging is capped before publishing any exports", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.Register(Action("original", "1", "go", "go", () => calls++));
            var old = Compile("go\n", registry);
            var before = registry.Snapshot();
            var first = Enumerable.Range(0, 2100)
                .Select(i => Action("large.one", "1", "id" + i, "one_" + i, () => { }))
                .ToArray();
            var second = Enumerable.Range(0, 2100)
                .Select(i => Action("large.two", "1", "id" + i, "two_" + i, () => { }))
                .ToArray();
            Argument(() => registry.RegisterProviders(new[] { first, second }));
            Argument(() => registry.ReplaceCatalog(new[] { first, second }));
            Assert(registry.Snapshot().Fingerprint == before.Fingerprint
                && registry.Snapshot().Commands.Count == 1, "oversized staging rolled back");
            Assert((await new MacroRuntime().RunAsync(old, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && calls == 1, "old snapshot runnable after oversized staging");
        });
        await check("Empty catalog reload unloads all providers and invalidates old code", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("old", "1", "go", "go", () => { }));
            var stale = Compile("go\n", registry);
            registry.ReplaceCatalog(Array.Empty<CommandDescriptor[]>());
            Assert(registry.Snapshot().Commands.Count == 0, "empty catalog");
            var result = await new MacroRuntime().RunAsync(stale, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.CatalogMismatch, "removed callback cannot execute");
            registry.Register(Action("new", "1", "go", "go", () => { }));
            Assert((await new MacroRuntime().RunAsync(
                Compile("go\n", registry), registry, new RecordingHost())).Status == MacroRunStatus.Completed,
                "clean catalog can be populated again");
        });
        await check("Active session lease blocks full reload and multi-unload", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", "go", () => { }));
            string before = registry.Snapshot().Fingerprint;
            using (registry.Acquire(registry.Snapshot()))
            {
                Invalid(() => registry.ReplaceCatalog(Array.Empty<CommandDescriptor[]>()));
                Invalid(() => registry.RemoveProviders(new[] { "p" }));
            }
            Assert(registry.Snapshot().Fingerprint == before, "no mutation during active run");
            return Task.CompletedTask;
        });
        await check("Actual in-flight callback prevents plugin reload until completion", async () =>
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("live", "1", "run", "long_action",
                CommandKind.Action, 0, 0, "", async (args, token) =>
                {
                    entered.TrySetResult(true);
                    await release.Task.WaitAsync(token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }));
            var compiled = Compile("long_action\n", registry);
            var running = new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Invalid(() => registry.ReplaceCatalog(Array.Empty<CommandDescriptor[]>()));
                Invalid(() => registry.RemoveProviders(new[] { "live" }));
                Assert(registry.Snapshot().Commands.Count == 1, "in-flight provider still present");
            }
            finally { release.TrySetResult(true); }
            Assert((await running).Status == MacroRunStatus.Completed, "callback completed");
            registry.ReplaceCatalog(Array.Empty<CommandDescriptor[]>());
            Assert(registry.Snapshot().Commands.Count == 0, "reload succeeds after lease release");
        });
        await check("Cancellation releases provider lease for subsequent unload", async () =>
        {
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = new CommandRegistry();
            registry.Register(new CommandDescriptor("live", "1", "run", "long_action",
                CommandKind.Action, 0, 0, "", async (args, token) =>
                {
                    entered.TrySetResult(true);
                    await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                    return MacroValue.Unit;
                }));
            var compiled = Compile("long_action\n", registry);
            using var cancel = new CancellationTokenSource();
            var running = new MacroRuntime().RunAsync(compiled, registry, new RecordingHost(),
                cancellationToken: cancel.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Invalid(() => registry.RemoveProviders(new[] { "live" }));
            }
            finally { cancel.Cancel(); }
            var result = await running.WaitAsync(TimeSpan.FromSeconds(3));
            Assert(result.Status == MacroRunStatus.Cancelled, "cancelled callback status");
            registry.RemoveProviders(new[] { "live" });
            Assert(registry.Snapshot().Commands.Count == 0, "lease released after cancellation");
        });
        await check("Multi-provider unload preserves remaining provider and blocks stale script", async () =>
        {
            var registry = new CommandRegistry();
            int kept = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("a", "1", "go", "action_a", () => { }) },
                new[] { Action("b", "1", "go", "action_b", () => { }) },
                new[] { Action("c", "1", "go", "action_c", () => kept++) }
            });
            var stale = Compile("action_a\n", registry);
            registry.RemoveProviders(new[] { "a", "b" });
            Assert(registry.Snapshot().Commands.Count == 1
                && registry.Snapshot().TryGet("action_c", out _), "unrelated provider retained");
            Assert((await new MacroRuntime().RunAsync(stale, registry, new RecordingHost())).Status
                == MacroRunStatus.CatalogMismatch, "old compiled program invalidated");
            var result = await new MacroRuntime().RunAsync(
                Compile("action_c\n", registry), registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && kept == 1, "retained provider runs");
        });
        await check("Unknown provider in multi-unload rolls back every removal", async () =>
        {
            var registry = new CommandRegistry();
            int called = 0;
            registry.Register(Action("a", "1", "go", "action_a", () => called++));
            var old = Compile("action_a\n", registry);
            string before = registry.Snapshot().Fingerprint;
            Invalid(() => registry.RemoveProviders(new[] { "a", "absent" }));
            Assert(registry.Snapshot().Fingerprint == before, "no partial unload");
            Assert((await new MacroRuntime().RunAsync(old, registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && called == 1, "old callback retained");
        });
        await check("Multi-unload rejects duplicates, empty and null requests", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "go", "go", () => { }));
            string before = registry.Snapshot().Fingerprint;
            Argument(() => registry.RemoveProviders(new[] { "p", "p" }));
            Argument(() => registry.RemoveProviders(Array.Empty<string>()));
            Argument(() => registry.RemoveProviders(new[] { "p", "" }));
            Argument(() => registry.RemoveProviders(null!));
            Assert(registry.Snapshot().Fingerprint == before, "invalid unload untouched");
            return Task.CompletedTask;
        });
        await check("Reloaded capability requirement denies execution before any effects", async () =>
        {
            var registry = new CommandRegistry();
            int effects = 0;
            registry.ReplaceCatalog(new[] { new[] {
                Action("plugin", "1", "go", "requires_audio", () => effects++, "audio")
            } });
            var host = new RecordingHost();
            var compiled = Compile("log \"must-not-log\"\nrequires_audio\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, host);
            Assert(result.Status == MacroRunStatus.CapabilityMissing
                && result.ErrorCode == "MM2-E-CAPABILITY" && host.Trace.Count == 0
                && effects == 0, "preflight prevents all effects");
        });
        await check("Automation and external plugin reload in one atomic generation", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            int oldCalls = 0, newCalls = 0;
            registry.ReplaceCatalog(new IEnumerable<CommandDescriptor>[] {
                AutomationProvider.CreateDescriptors(),
                new[] { Action("external", "1", "notify", "notify", () => oldCalls++) }
            });
            var before = Compile("key \"F1\"\nnotify\n", registry);
            var first = await new MacroRuntime().RunAsync(before, registry, host);
            Assert(first.Status == MacroRunStatus.Completed && oldCalls == 1
                && host.Trace.Contains("KEY:F1"), "Automation and plugin executed");
            registry.ReplaceCatalog(new IEnumerable<CommandDescriptor>[] {
                AutomationProvider.CreateDescriptors(host),
                new[] { Action("external", "2", "notify", "notify", () => newCalls++) }
            });
            Assert((await new MacroRuntime().RunAsync(before, registry, host)).Status
                == MacroRunStatus.CatalogMismatch && newCalls == 0, "old generation rejected");
            var after = Compile("key \"F2\"\nnotify\n", registry);
            var fresh = await new MacroRuntime().RunAsync(after, registry, host);
            Assert(fresh.Status == MacroRunStatus.Completed && newCalls == 1
                && host.Trace.Contains("KEY:F2"), "reloaded Automation and plugin executed");
        });
        await check("Automation export factories reject null and expose immutable snapshots", () =>
        {
            var descriptors = AutomationProvider.CreateDescriptors();
            Assert(descriptors.Count >= 4, "Automation command catalog available without host");
            try
            {
                ((IList<CommandDescriptor>)descriptors)[0] = descriptors[0];
                throw new Exception("Automation export list unexpectedly writable");
            }
            catch (NotSupportedException) { }
            Argument(() => AutomationProvider.CreateDescriptors(null!));
            return Task.CompletedTask;
        });
        await check("Same-metadata reload invalidates prior callback snapshot", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0, newCalls = 0;
            registry.Register(Action("p", "1", "go", "go", () => oldCalls++));
            var old = Compile("go\n", registry);
            registry.ReplaceCatalog(new[] { new[] { Action("p", "1", "go", "go", () => newCalls++) } });
            Assert((await new MacroRuntime().RunAsync(old, registry, new RecordingHost())).Status
                == MacroRunStatus.CatalogMismatch && oldCalls == 0 && newCalls == 0,
                "old callback cannot survive same-version reload");
            Assert((await new MacroRuntime().RunAsync(
                Compile("go\n", registry), registry, new RecordingHost())).Status
                == MacroRunStatus.Completed && newCalls == 1, "fresh callback invoked");
        });
    }

    private static CommandDescriptor Action(string provider, string version, string id,
        string name, Action effect, string capability = "")
        => new CommandDescriptor(provider, version, id, name, CommandKind.Action, 0, 0,
            capability, (args, token) =>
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
