using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Automation;

internal static class ProviderLifecycleTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Multi-provider registration installs complete catalog and executes", async () =>
        {
            var registry = new CommandRegistry();
            int a = 0, b = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("first", "1", "run", "run_first", () => a++) },
                new[] { Action("second", "1", "run", "run_second", () => b++) }
            });
            var compiled = Compile("run_first\nrun_second\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && a == 1 && b == 1, "both providers executed");
        });
        await check("Multi-provider registration collision rolls back all exports", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("existing", "1", "run", "reserved", () => { }));
            var before = registry.Snapshot();
            ExpectInvalid(() => registry.RegisterProviders(new[] {
                new[] { Action("first", "1", "run", "new_first", () => { }) },
                new[] { Action("second", "1", "run", "reserved", () => { }) }
            }));
            Assert(registry.Snapshot().Fingerprint == before.Fingerprint, "fingerprint retained");
            Assert(!registry.Snapshot().TryGet("new_first", out _), "no partial install");
            await AssertCompleted(Compile("reserved\n", registry), registry);
        });
        await check("Multi-provider upgrade swaps both exports and rejects stale scripts", async () =>
        {
            var registry = new CommandRegistry();
            int prior = 0, current = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("first", "1", "run", "first_old", () => prior++) },
                new[] { Action("second", "1", "run", "second_old", () => prior++) }
            });
            var stale = Compile("first_old\nsecond_old\n", registry);
            registry.ReplaceProviders(new[] {
                new[] { Action("first", "2", "run", "first_new", () => current++) },
                new[] { Action("second", "2", "run", "second_new", () => current++) }
            });
            var staleResult = await new MacroRuntime().RunAsync(stale, registry, new RecordingHost());
            Assert(staleResult.Status == MacroRunStatus.CatalogMismatch && prior == 0, "old script invalidated");
            var fresh = Compile("first_new\nsecond_new\n", registry);
            var result = await new MacroRuntime().RunAsync(fresh, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && current == 2, "both upgraded callbacks");
        });
        await check("Multi-provider upgrade failure preserves old runnable catalog", async () =>
        {
            var registry = new CommandRegistry();
            int prior = 0;
            registry.RegisterProviders(new[] {
                new[] { Action("first", "1", "run", "first_old", () => prior++) },
                new[] { Action("second", "1", "run", "second_old", () => prior++) }
            });
            var compiled = Compile("first_old\nsecond_old\n", registry);
            var before = registry.Snapshot();
            ExpectInvalid(() => registry.ReplaceProviders(new[] {
                new[] { Action("first", "2", "run", "first_new", () => { }) },
                new[] { Action("second", "2", "run", "first_new", () => { }) }
            }));
            Assert(registry.Snapshot().Fingerprint == before.Fingerprint, "upgrade rolled back");
            await AssertCompleted(compiled, registry);
            Assert(prior == 2, "old callbacks retained");
        });
        await check("Multi-provider transaction validates duplicates and active leases", () =>
        {
            var registry = new CommandRegistry();
            ExpectArgument(() => registry.RegisterProviders(Array.Empty<CommandDescriptor[]>()));
            ExpectArgument(() => registry.RegisterProviders(new[] {
                new[] { Action("p", "1", "a", "a", () => { }) },
                new[] { Action("p", "1", "b", "b", () => { }) }
            }));
            registry.Register(Action("p", "1", "a", "a", () => { }));
            using (registry.Acquire(registry.Snapshot()))
            {
                ExpectInvalid(() => registry.RegisterProviders(new[] {
                    new[] { Action("q", "1", "b", "b", () => { }) }
                }));
                ExpectInvalid(() => registry.ReplaceProviders(new[] {
                    new[] { Action("p", "2", "a", "a", () => { }) }
                }));
            }
            Assert(registry.Snapshot().Commands.Count == 1, "leased catalog intact");
            return Task.CompletedTask;
        });
        await check("Atomic batch registers action and predicate with shared catalog", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.RegisterProvider(new[] {
                Action("audio", "1", "play", "audio_play", () => calls++),
                Predicate("audio", "1", "ready", "audio_ready")
            });
            var compiled = Compile("if audio_ready() {\naudio_play\n}\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && calls == 1, "atomic provider E2E");
            Assert(registry.Snapshot().Commands.Count == 2, "catalog exposes batch");
        });
        await check("Batch collision rolls back all exports and catalog identity", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("one", "1", "first", "used", () => { }));
            string before = registry.Snapshot().Fingerprint;
            using var lease = registry.Acquire(registry.Snapshot());
            lease.Dispose();
            ExpectInvalid(() => registry.RegisterProvider(new[] {
                Action("two", "1", "safe", "temporary", () => { }),
                Action("two", "1", "collide", "used", () => { })
            }));
            Assert(registry.Snapshot().Fingerprint == before, "fingerprint stable");
            Assert(!registry.Snapshot().TryGet("temporary", out _), "no partial exports");
            var compiled = Compile("used\n", registry);
            return AssertCompleted(compiled, registry);
        });
        await check("Duplicate stable IDs in batch roll back", () =>
        {
            var registry = new CommandRegistry();
            ExpectInvalid(() => registry.RegisterProvider(new[] {
                Action("p", "1", "same", "left", () => { }),
                Action("p", "1", "same", "right", () => { })
            }));
            Assert(registry.Snapshot().Commands.Count == 0, "rollback duplicate ID");
            return Task.CompletedTask;
        });
        await check("Batch mixed versions and mixed providers rejected atomically", () =>
        {
            var registry = new CommandRegistry();
            ExpectArgument(() => registry.RegisterProvider(new[] {
                Action("p", "1", "first", "first", () => { }),
                Action("p", "2", "second", "second", () => { })
            }));
            ExpectArgument(() => registry.RegisterProvider(new[] {
                Action("p", "1", "first", "first", () => { }),
                Action("q", "1", "second", "second", () => { })
            }));
            Assert(registry.Snapshot().Commands.Count == 0, "mixed batch rollback");
            return Task.CompletedTask;
        });
        await check("Empty, null, and invalid provider requests reject", () =>
        {
            var registry = new CommandRegistry();
            ExpectArgument(() => registry.RegisterProvider(Array.Empty<CommandDescriptor>()));
            ExpectArgument(() => registry.RegisterProvider(new CommandDescriptor[] { null! }));
            try { registry.RegisterProvider(null!); throw new Exception("accepted null batch"); }
            catch (ArgumentNullException) { }
            ExpectArgument(() => registry.ReplaceProvider("p", new[] { Action("different", "1", "x", "x", () => { }) }));
            Assert(registry.Snapshot().Commands.Count == 0, "registry unmodified");
            return Task.CompletedTask;
        });
        await check("Valid provider replacement invalidates stale compiled snapshot", async () =>
        {
            var registry = new CommandRegistry();
            int prior = 0, current = 0;
            registry.RegisterProvider(new[] { Action("plugin", "1", "send", "send", () => prior++) });
            var old = Compile("send\n", registry);
            registry.ReplaceProvider("plugin", new[] { Action("plugin", "2", "send", "send", () => current++) });
            var stale = await new MacroRuntime().RunAsync(old, registry, new RecordingHost());
            Assert(stale.Status == MacroRunStatus.CatalogMismatch && prior == 0 && current == 0, "old callback blocked");
            var updated = Compile("send\n", registry);
            var result = await new MacroRuntime().RunAsync(updated, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && current == 1 && prior == 0, "fresh callback");
        });
        await check("Bad replacement preserves previous provider and runnable snapshot", async () =>
        {
            var registry = new CommandRegistry();
            int oldCalls = 0;
            registry.RegisterProvider(new[] { Action("original", "1", "do", "do_it", () => oldCalls++) });
            registry.Register(Action("other", "1", "name", "reserved_by_other", () => { }));
            var compiled = Compile("do_it\n", registry);
            var fingerprint = registry.Snapshot().Fingerprint;
            ExpectInvalid(() => registry.ReplaceProvider("original", new[] {
                Action("original", "2", "do", "new_export", () => { }),
                Action("original", "2", "other", "reserved_by_other", () => { })
            }));
            Assert(registry.Snapshot().Fingerprint == fingerprint, "no partial upgrade");
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && oldCalls == 1, "old callback still valid");
            Assert(!registry.Snapshot().TryGet("new_export", out _), "new export rolled back");
        });
        await check("Register or replace refused while compiled session is leased", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("plugin", "1", "x", "run_x", () => { }));
            using (var lease = registry.Acquire(registry.Snapshot()))
            {
                ExpectInvalid(() => registry.RegisterProvider(new[] { Action("other", "1", "y", "run_y", () => { }) }));
                ExpectInvalid(() => registry.ReplaceProvider("plugin", new[] { Action("plugin", "2", "x", "run_x", () => { }) }));
                ExpectInvalid(() => registry.RemoveProvider("plugin"));
            }
            registry.RemoveProvider("plugin");
            Assert(registry.Snapshot().Commands.Count == 0, "provider unload after release");
            return Task.CompletedTask;
        });
        await check("Invalid capability metadata is rejected before catalog mutation", () =>
        {
            var registry = new CommandRegistry();
            ExpectArgument(() => new CommandDescriptor("p", "1", "a", "a", CommandKind.Action,
                0, 0, "keyboard\nprivate", (args, token) => Task.FromResult(MacroValue.Unit)));
            ExpectArgument(() => new CommandDescriptor("p", "1", "a", "a", CommandKind.Action,
                0, 0, " keyboard", (args, token) => Task.FromResult(MacroValue.Unit)));
            Assert(registry.Snapshot().Commands.Count == 0, "invalid metadata not registered");
            return Task.CompletedTask;
        });
        await check("Unknown provider replacement fails without side effects", () =>
        {
            var registry = new CommandRegistry();
            ExpectInvalid(() => registry.ReplaceProvider("absent", new[] { Action("absent", "1", "x", "run_x", () => { }) }));
            Assert(registry.Snapshot().Commands.Count == 0, "no implicit new provider");
            return Task.CompletedTask;
        });
        await check("Replacement preserves exports of other providers", async () =>
        {
            var registry = new CommandRegistry();
            int first = 0, second = 0;
            registry.RegisterProvider(new[] { Action("a", "1", "x", "first", () => { }) });
            registry.RegisterProvider(new[] { Action("b", "1", "y", "second", () => second++) });
            registry.ReplaceProvider("a", new[] { Action("a", "2", "z", "third", () => first++) });
            var compiled = Compile("third\nsecond\n", registry);
            var result = await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && first == 1 && second == 1, "retained provider");
        });
        await check("Automation pack collision never partially installs built-in actions", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("external", "1", "key", "key", () => { }));
            string before = registry.Snapshot().Fingerprint;
            ExpectInvalid(() => AutomationProvider.Register(registry, new RecordingHost()));
            var after = registry.Snapshot();
            Assert(after.Fingerprint == before && after.Commands.Count == 1, "atomic Automation rollback");
            Assert(!after.TryGet("click", out _) && !after.TryGet("ocr", out _), "no partial pack");
            return Task.CompletedTask;
        });
        await check("Automation extension pack installs atomically with basic commands", async () =>
        {
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var catalog = registry.Snapshot();
            Assert(catalog.TryGet("keydown", out _) && catalog.TryGet("pixel", out _)
                && catalog.TryGet("sr_result", out _), "extended exports published");
            var script = Compile("key \"F1\"\nlog \"ready\"\n", registry);
            var result = await new MacroRuntime().RunAsync(script, registry, host);
            Assert(result.Status == MacroRunStatus.Completed, "end-to-end Automation pack");
            Assert(host.Trace.Contains("LOG:ready"), "host trace");
        });
        await check("Snapshot list does not mutate when provider is replaced", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action("p", "1", "x", "old_export", () => { }));
            var before = registry.Snapshot();
            registry.ReplaceProvider("p", new[] { Action("p", "2", "y", "new_export", () => { }) });
            Assert(before.TryGet("old_export", out _) && !before.TryGet("new_export", out _), "old snapshot is stable");
            Assert(registry.Snapshot().TryGet("new_export", out _), "new snapshot correct");
            return Task.CompletedTask;
        });
    }

    private static CommandDescriptor Action(string provider, string version, string id, string name, Action invoked)
        => new CommandDescriptor(provider, version, id, name, CommandKind.Action, 0, 0, "",
            (args, token) => { token.ThrowIfCancellationRequested(); invoked(); return Task.FromResult(MacroValue.Unit); });

    private static CommandDescriptor Predicate(string provider, string version, string id, string name)
        => new CommandDescriptor(provider, version, id, name, CommandKind.Function, 0, 0, "",
            (args, token) => Task.FromResult(MacroValue.From(true)), resultKind: MacroValueKind.Bool);

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Assert(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static async Task AssertCompleted(CompiledProgram program, CommandRegistry registry)
    {
        var result = await new MacroRuntime().RunAsync(program, registry, new RecordingHost());
        Assert(result.Status == MacroRunStatus.Completed, "prior registry continues working");
    }

    private static void ExpectInvalid(Action action)
    {
        try { action(); throw new Exception("operation unexpectedly accepted"); }
        catch (InvalidOperationException) { }
    }

    private static void ExpectArgument(Action action)
    {
        try { action(); throw new Exception("operation unexpectedly accepted"); }
        catch (ArgumentException) { }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
