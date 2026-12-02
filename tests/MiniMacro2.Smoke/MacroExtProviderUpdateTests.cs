using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>End-to-end provider unload boundaries across registry and physical host.</summary>
internal static class MacroExtProviderUpdateTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static CommandDescriptor Action(string version, string name, Action effect)
        => new CommandDescriptor("host.plugin", version, name, name,
            CommandKind.Action, 0, 0, "", (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                effect();
                return Task.FromResult(MacroValue.Unit);
            });

    private static CompiledProgram Compile(CommandRegistry registry, string script)
    {
        var compilation = new MacroCompiler().Compile(script, registry);
        Require(compilation.Success, "compile: " + string.Join(";", compilation.Diagnostics));
        return compilation.Program!;
    }

    private static ProviderCatalogChanges Replace(CommandDescriptor replacement, string previous)
        => new ProviderCatalogChanges(
            Array.Empty<IEnumerable<CommandDescriptor>>(),
            new[] { new[] { replacement } }, Array.Empty<string>(),
            new Dictionary<string, string> { [replacement.ProviderId] = previous });

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(5);
        Require(condition(), "asynchronous transition timed out");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("MacroExt provider update swaps callbacks after both gates close", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            int oldCalls = 0, newCalls = 0;
            registry.Register(Action("1", "old_action", () => oldCalls++));
            var previous = Compile(registry, "old_action\n");
            using (var update = await MacroExtProviderUpdate.BeginAndCancelAsync(registry, host))
            {
                Require(registry.ActivitySnapshot().MaintenanceActive &&
                    host.AdmissionSnapshot.IsInMaintenance, "both gates closed");
                Require(host.TryAcquireSession() == null &&
                    await host.AcquireSessionAsync(CancellationToken.None) == null,
                    "new host lease denied during update");
                var denied = await new MacroRuntime().RunAsync(previous, registry, host);
                Require(denied.ErrorCode == "MM2-E-CATALOG-MAINTENANCE", "no old callback");
                var snapshot = update.Snapshot();
                Require(update.TryApplyChanges(snapshot.Revision,
                    Replace(Action("2", "new_action", () => newCalls++), "1")),
                    "transaction committed");
                Require(!update.TryApplyChanges(snapshot.Revision,
                    Replace(Action("3", "other_action", () => { }), "2")),
                    "stale transaction refused");
                Require(oldCalls == 0 && newCalls == 0, "no effects during maintenance");
            }
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "both gates reopened");
            var stale = await new MacroRuntime().RunAsync(previous, registry, host);
            Require(stale.Status == MacroRunStatus.CatalogMismatch, "old compiled binding invalidated");
            var next = await new MacroRuntime().RunAsync(Compile(registry, "new_action\n"), registry, host);
            Require(next.Status == MacroRunStatus.Completed && oldCalls == 0 && newCalls == 1,
                "new callback executes exactly once");
        });

        await check("MacroExt provider update cancels runtime and releases held key before unload", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            host.OnTypeText += _ => { };
            host.OnWaitAsync += (_, token) =>
            {
                started.TrySetResult(true);
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            };
            var script = Compile(registry, "keydown 'Ctrl'\nwait 10s\n");
            var running = new MacroRuntime().RunAsync(script, registry, host);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            using (var update = await MacroExtProviderUpdate.BeginAndCancelAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4)))
            {
                var result = await running.WaitAsync(TimeSpan.FromSeconds(4));
                Require(result.Status == MacroRunStatus.Cancelled, "running script cancelled");
                Require(trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up" }),
                    "physical key released before update window");
                Require(!host.HasPotentiallyHeldInput &&
                    host.AdmissionSnapshot.ActiveSessions == 0, "physical host fully drained");
            }
        });

        await check("MacroExt non-cancelling update waits for normal callback completion", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            registry.Register(new CommandDescriptor("host.plugin", "1", "slow", "slow",
                CommandKind.Action, 0, 0, "", async (_, token) =>
                {
                    entered.TrySetResult(true);
                    await release.Task.ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return MacroValue.Unit;
                }));
            var running = new MacroRuntime().RunAsync(Compile(registry, "slow\n"), registry, host);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            Require(!pending.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
                "registry closes before normal callback completes");
            release.TrySetResult(true);
            Require((await running.WaitAsync(TimeSpan.FromSeconds(4))).Status ==
                MacroRunStatus.Completed, "normal callback not cancelled");
            using (var update = await pending.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(host.AdmissionSnapshot.IsInMaintenance,
                    "host also paused after normal completion");
        });

        await check("MacroExt provider update drains external host owner and rejects pending waiters", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost(2);
            var owner = host.TryAcquireSession();
            Require(owner != null, "external host owner");
            var pending = host.AcquireSessionAsync(CancellationToken.None);
            await Until(() => host.AdmissionSnapshot.PendingWaiters == 1);
            var updateTask = MacroExtProviderUpdate.BeginAndCancelAsync(registry, host);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            Require(await pending.WaitAsync(TimeSpan.FromSeconds(4)) == null,
                "queued physical host callback denied");
            Require(!updateTask.IsCompleted, "external owner still blocks update");
            owner!.Dispose();
            using (var update = await updateTask.WaitAsync(TimeSpan.FromSeconds(4)))
                Require(host.AdmissionSnapshot.ActiveSessions == 0 &&
                    host.AdmissionSnapshot.PendingWaiters == 0, "host fully quiescent");
            using var admitted = host.TryAcquireSession();
            Require(admitted != null, "admission resumed after update");
        });

        await check("MacroExt held keyboard input rejects update without trapping registry", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            try
            {
                using var forbidden = await MacroExtProviderUpdate.BeginAndCancelAsync(registry, host);
                throw new Exception("unsafe update allowed");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Physical input recovery")) { }
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "both gates restored after refusal");
            await host.CleanupAsync(CancellationToken.None);
            using (var update = await MacroExtProviderUpdate.BeginAndCancelAsync(registry, host))
                Require(!host.HasPotentiallyHeldInput, "recovery acknowledged by physical host");
            Require(trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up" }), "cleanup completed");
        });

        await check("MacroExt provider update cancellation while waiting reopens both gates", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var owner = host.TryAcquireSession();
            using var stop = new CancellationTokenSource();
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host, stop.Token);
            await Until(() => host.AdmissionSnapshot.IsInMaintenance);
            stop.Cancel();
            try
            {
                using var denied = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled update succeeded");
            }
            catch (OperationCanceledException) { }
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "no maintenance lease leaked");
            owner!.Dispose();
            using var acquired = host.TryAcquireSession();
            Require(acquired != null, "host available after cancellation");
        });

        await check("MacroExt provider update refuses nested maintenance and stale update owner", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            try
            {
                try
                {
                    using var duplicate = await MacroExtProviderUpdate.BeginAsync(registry, host);
                    throw new Exception("nested update accepted");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("maintenance")) { }
            }
            finally { update.Dispose(); }
            update.Dispose();
            try { update.Snapshot(); throw new Exception("disposed owner still usable"); }
            catch (ObjectDisposedException) { }
            using var reopened = await MacroExtProviderUpdate.BeginAsync(registry, host);
            Require(reopened.Snapshot().Revision == registry.Snapshot().Revision,
                "new maintenance owner valid");
        });

        await check("MacroExt direct input callbacks cannot bypass provider maintenance", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            int callbacks = 0;
            host.OnTypeText += _ => callbacks++;
            host.OnSendKeyboardKey += (_, _) => callbacks++;
            using (var update = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                try
                {
                    await host.TypeAsync("forbidden", CancellationToken.None);
                    throw new Exception("direct type during maintenance accepted");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("admission is closed")) { }
                try
                {
                    await host.KeyAsync("F1", CancellationToken.None);
                    throw new Exception("direct key during maintenance accepted");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("admission is closed")) { }
                Require(callbacks == 0 && !host.HasPotentiallyHeldInput,
                    "no input or journal mutation while paused");
            }
            await host.TypeAsync("allowed", CancellationToken.None);
            Require(callbacks == 1, "legacy direct input resumes after maintenance");
        });

        await check("MacroExt invalid provider transaction rolls back under exclusive window", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            registry.Register(Action("1", "work", () => { }));
            using (var update = await MacroExtProviderUpdate.BeginAsync(registry, host))
            {
                var revision = update.Snapshot().Revision;
                var invalid = new ProviderCatalogChanges(
                    new[] { new[] { Action("2", "work", () => { }) } },
                    Array.Empty<IEnumerable<CommandDescriptor>>(), Array.Empty<string>());
                try
                {
                    update.TryApplyChanges(revision, invalid);
                    throw new Exception("collision accepted");
                }
                catch (InvalidOperationException) { }
                Require(update.Snapshot().Revision == revision, "failed transaction unchanged");
                Require(registry.ActivitySnapshot().MaintenanceActive &&
                    host.AdmissionSnapshot.IsInMaintenance, "failure did not open gates");
            }
            Require((await new MacroRuntime().RunAsync(Compile(registry, "work\n"),
                registry, host)).Status == MacroRunStatus.Completed,
                "old callback remains usable after failed update");
        });

        await check("MacroExt pre-cancelled provider update never acquires either gate", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            try
            {
                using var update = await MacroExtProviderUpdate.BeginAndCancelAsync(
                registry, host, stop.Token); throw new Exception("pre-cancel accepted");
            }
            catch (OperationCanceledException) { }
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "no leaked gate");
        });
    }
}
