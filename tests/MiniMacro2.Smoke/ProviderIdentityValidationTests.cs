using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// A third-party host must not be able to bypass the descriptor's identity
/// contract using provider removal, version guards or catalog maintenance.
/// No plugin DLL, network access or real input is required.
/// </summary>
internal static class ProviderIdentityValidationTests
{
    private static CommandDescriptor Action(string provider = "safe", string version = "1",
        string commandId = "execute", Action? callback = null)
        => new CommandDescriptor(provider, version, commandId, "signal", CommandKind.Action,
            0, 0, "", (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                callback?.Invoke();
                return Task.FromResult(MacroValue.Unit);
            });

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Reject(Action change)
    {
        try { change(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Malformed provider identity was accepted");
    }

    private static ProviderCatalogChanges RemoveWithGuard(string providerId, string expectedVersion)
        => new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
            Array.Empty<CommandDescriptor[]>(), new[] { providerId },
            new[] { new KeyValuePair<string, string>(providerId, expectedVersion) });

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Registration rejects oversized, unpaired or control provider metadata", () =>
        {
            foreach (string invalid in new[] { "", " ", "bad\nname", "bad\0name", "bad\tname",
                new string('a', 257), "broken\uD800", "\uDC00" })
            {
                Reject(() => Action(provider: invalid));
                Reject(() => Action(commandId: invalid));
            }
            foreach (string invalid in new[] { "", " ", "v\n2", "v\0", "\uD800", new string('v', 65) })
                Reject(() => Action(version: invalid));
            return Task.CompletedTask;
        });

        await check("Direct provider lifecycle methods share registration identity constraints", () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action());
            var revision = registry.Snapshot().Revision;
            foreach (string invalid in new[] { "bad\nname", "bad\0name", "\uD800", new string('p', 257) })
            {
                Reject(() => registry.RemoveProvider(invalid));
                Reject(() => registry.RemoveProviderIfVersion(invalid, "1"));
                Reject(() => registry.ReplaceProvider(invalid, new[] { Action() }));
                Reject(() => registry.ReplaceProviderIfVersion(invalid, "1", new[] { Action() }));
                Reject(() => registry.RemoveProviders(new[] { "safe", invalid }));
            }
            foreach (string invalid in new[] { "bad\nversion", "\uD800", new string('v', 65) })
            {
                Reject(() => registry.RemoveProviderIfVersion("safe", invalid));
                Reject(() => registry.ReplaceProviderIfVersion("safe", invalid, new[] { Action() }));
            }
            Require(registry.Snapshot().Revision == revision && registry.Snapshot().Commands.Count == 1,
                "rejected lifecycle requests must never remove or replace an export");
            return Task.CompletedTask;
        });

        await check("Version-guard and removal staging rejects invalid identity atomically", async () =>
        {
            var registry = new CommandRegistry();
            int calls = 0;
            registry.Register(Action(callback: () => calls++));
            var initial = registry.Snapshot();
            var compiled = new MacroCompiler().Compile("signal\n", registry);
            Require(compiled.Success && compiled.Program != null, "plugin macro compiles");
            foreach (string invalid in new[] { "safe\n", new string('x', 257), "\uD800" })
            {
                Reject(() => new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                    Array.Empty<CommandDescriptor[]>(), new[] { "safe", invalid }));
                Reject(() => RemoveWithGuard(invalid, "1"));
            }
            foreach (string invalid in new[] { "1\n", new string('v', 65), "\uDC00" })
                Reject(() => RemoveWithGuard("safe", invalid));
            Require(registry.Snapshot().Revision == initial.Revision && registry.Snapshot().Fingerprint == initial.Fingerprint,
                "malformed staging leaves exact catalog generation and fingerprint intact");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed && calls == 1,
                "rejected unload cannot remove the callback used by an old compiled macro");
        });

        await check("Maintenance rejects invalid removal and preserves its lease and catalog", async () =>
        {
            var registry = new CommandRegistry();
            registry.Register(Action());
            using var lease = await registry.BeginMaintenanceAsync();
            var before = lease.Snapshot();
            Reject(() => lease.TryApplyChanges(before.Revision,
                new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                    Array.Empty<CommandDescriptor[]>(), new[] { "safe\0" })));
            Require(lease.Snapshot().Revision == before.Revision &&
                registry.ActivitySnapshot().MaintenanceActive,
                "invalid host input cannot bypass or abandon the exclusive lease");
        });

        await check("Boundary-sized UTF-8 provider identities remain compatible with reload", async () =>
        {
            string providerId = new string('p', 256);
            string version = new string('v', 64);
            string commandId = new string('c', 256);
            var registry = new CommandRegistry();
            registry.Register(Action(providerId, version, commandId));
            var plan = RemoveWithGuard(providerId, version);
            Require(registry.TryApplyChanges(registry.Snapshot().Revision, plan),
                "maximum legal identifiers can be removed under an exact version guard");
            Require(registry.Snapshot().Commands.Count == 0, "bounded guarded unload takes effect");
            registry.Register(Action("plugin.µ", "β1", "run"));
            registry.RemoveProviderIfVersion("plugin.µ", "β1");
            Require(registry.Snapshot().Commands.Count == 0, "valid Unicode identifiers remain supported");
            await Task.CompletedTask;
        });
    }
}
