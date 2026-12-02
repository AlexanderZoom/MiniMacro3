using System.Globalization;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class RegistryScaleAndRunDiagnosticsTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Large provider installs atomically and resolves last export", async () =>
        {
            var registry = new CommandRegistry();
            int invoked = 0;
            registry.RegisterProvider(Exports(2048, () => invoked++));
            Assert(registry.Snapshot().Commands.Count == 2048, "complete catalog");
            var compiled = new MacroCompiler().Compile("cmd_2047\n", registry);
            Assert(compiled.Success, "bind last export");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed && invoked == 1, "invoke last export exactly once");
        });
        await check("Catalog command cap rejects overflow without changing previous generation", async () =>
        {
            var registry = new CommandRegistry();
            registry.RegisterProvider(Exports(CommandRegistry.MaxCatalogCommands, () => { }));
            var compiled = new MacroCompiler().Compile("cmd_4095\n", registry);
            Assert(compiled.Success, "compile at catalog limit");
            string fingerprint = registry.Snapshot().Fingerprint;
            ExpectInvalid(() => registry.Register(Action("other", "extra", "extra")));
            Assert(registry.Snapshot().Commands.Count == CommandRegistry.MaxCatalogCommands, "limit unchanged");
            Assert(registry.Snapshot().Fingerprint == fingerprint, "snapshot unchanged");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Assert(result.Status == MacroRunStatus.Completed, "old compiled program still runnable");
        });
        await check("Provider replacement reuses freed capacity and invalidates old snapshot", async () =>
        {
            var registry = new CommandRegistry();
            registry.RegisterProvider(Exports(256, () => { }));
            var old = new MacroCompiler().Compile("cmd_255\n", registry);
            Assert(old.Success, "old binding");
            var replacement = Enumerable.Range(0, 256).Select(i => new CommandDescriptor(
                "scale", "2", "new_" + i, "new_cmd_" + i, CommandKind.Action, 0, 0, "",
                (a, t) => Task.FromResult(MacroValue.Unit)));
            registry.ReplaceProvider("scale", replacement);
            Assert(registry.Snapshot().Commands.Count == 256, "replacement does not consume extra capacity");
            var stale = await new MacroRuntime().RunAsync(old.Program!, registry, new RecordingHost());
            Assert(stale.Status == MacroRunStatus.CatalogMismatch && stale.RunId != Guid.Empty,
                "old generation denied with correlation ID");
            var updated = new MacroCompiler().Compile("new_cmd_255\n", registry);
            Assert(updated.Success, "new binding");
            var fresh = await new MacroRuntime().RunAsync(updated.Program!, registry, new RecordingHost());
            Assert(fresh.Status == MacroRunStatus.Completed, "replacement executes");
        });
        await check("Oversized enumerable stops after catalog cap without committing", () =>
        {
            var registry = new CommandRegistry();
            int yielded = 0;
            IEnumerable<CommandDescriptor> Flood()
            {
                for (int i = 0; i < 100000; i++)
                {
                    yielded++;
                    yield return Action("flood", "id_" + i, "flood_" + i);
                }
            }
            ExpectArgument(() => registry.RegisterProvider(Flood()));
            Assert(yielded == CommandRegistry.MaxCatalogCommands + 1, "bounded enumeration");
            Assert(registry.Snapshot().Commands.Count == 0, "no partial registration");
            return Task.CompletedTask;
        });
        await check("Invalid provider metadata size rejects before registration", () =>
        {
            ExpectArgument(() => Action(new string('p', 257), "id", "name"));
            ExpectArgument(() => Action("p", "id", new string('n', 129)));
            ExpectArgument(() => new CommandDescriptor("p", "1", "id", "name", CommandKind.Action,
                0, 0, new string('c', 257), (a, t) => Task.FromResult(MacroValue.Unit)));
            ExpectArgument(() => new CommandDescriptor("p", "1", "id", "name", CommandKind.Action,
                0, 0, "", (a, t) => Task.FromResult(MacroValue.Unit), help: new string('h', 8193)));
            ExpectArgument(() => Action("p\uD800", "id", "name"));
            ExpectArgument(() => new CommandDescriptor("p", "1", "id", "name", CommandKind.Action,
                0, 0, "", (a, t) => Task.FromResult(MacroValue.Unit), help: "bad\uD800"));
            return Task.CompletedTask;
        });
        await check("Catalog identity is culture independent", () =>
        {
            var old = CultureInfo.CurrentCulture;
            try
            {
                var registry = new CommandRegistry();
                registry.Register(Action("p", "id", "cmd"));
                string before = registry.Snapshot().Fingerprint;
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
                Assert(registry.Snapshot().Fingerprint == before, "fingerprint must be invariant");
            }
            finally { CultureInfo.CurrentCulture = old; }
            return Task.CompletedTask;
        });
        await check("RunId correlates success, failure and independent sessions", async () =>
        {
            var registry = new CommandRegistry();
            var good = new MacroCompiler().Compile("log \"ok\"\n", registry);
            var bad = new MacroCompiler().Compile("log \"ok\"\n", registry);
            Assert(good.Success && bad.Success, "compile");
            var results = await Task.WhenAll(
                new MacroRuntime().RunAsync(good.Program!, registry, new RecordingHost()),
                new MacroRuntime().RunAsync(good.Program!, registry, new RecordingHost()));
            Assert(results.All(r => r.Status == MacroRunStatus.Completed && r.RunId != Guid.Empty), "success IDs");
            Assert(results[0].RunId != results[1].RunId, "unique concurrent IDs");
            var missing = await new MacroRuntime().RunAsync(bad.Program!, registry, new RecordingHost(), "absent");
            Assert(missing.Status == MacroRunStatus.Faulted && missing.RunId != Guid.Empty, "preflight ID");
            using var source = new CancellationTokenSource();
            source.Cancel();
            var cancelled = await new MacroRuntime().RunAsync(good.Program!, registry, new RecordingHost(),
                cancellationToken: source.Token);
            Assert(cancelled.Status == MacroRunStatus.Cancelled && cancelled.RunId != Guid.Empty, "cancel ID");
            Assert(cancelled.RunId != missing.RunId, "separate attempts");
        });
    }

    private static IEnumerable<CommandDescriptor> Exports(int count, Action invoke)
        => Enumerable.Range(0, count).Select(i => new CommandDescriptor("scale", "1", "id_" + i,
            "cmd_" + i, CommandKind.Action, 0, 0, "", (a, t) =>
            {
                invoke();
                return Task.FromResult(MacroValue.Unit);
            }));

    private static CommandDescriptor Action(string provider, string id, string name)
        => new CommandDescriptor(provider, "1", id, name, CommandKind.Action, 0, 0, "",
            (a, t) => Task.FromResult(MacroValue.Unit));

    private static void ExpectArgument(Action action)
    {
        try { action(); throw new Exception("invalid metadata accepted"); }
        catch (ArgumentException) { }
    }

    private static void ExpectInvalid(Action action)
    {
        try { action(); throw new Exception("invalid registration accepted"); }
        catch (InvalidOperationException) { }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
