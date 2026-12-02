using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Terminal registry/physical-host shutdown, cancellation and recovery.</summary>
internal static class ProviderShutdownTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task Until(Func<bool> condition)
    {
        var limit = DateTime.UtcNow.AddSeconds(4);
        while (!condition() && DateTime.UtcNow < limit) await Task.Delay(5);
        Require(condition(), "shutdown transition timed out");
    }

    private static CompiledProgram Compile(CommandRegistry registry, string source)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success, "compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static CommandDescriptor Slow(TaskCompletionSource<bool> entered)
        => new CommandDescriptor("shutdown.plugin", "1", "wait", "shutdown_wait",
            CommandKind.Action, 0, 0, "", async (_, token) =>
            {
                entered.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return MacroValue.Unit;
            });

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Registry shutdown is terminal and gives a distinct runtime diagnostic", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = Compile(registry, "log 'before'\n");
            await registry.ShutdownAsync();
            Require(registry.ActivitySnapshot().IsShutdown, "visible shutdown flag");
            var host = new RecordingHost();
            var blocked = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(blocked.Status == MacroRunStatus.Faulted &&
                blocked.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN" && host.Trace.Count == 0,
                "no callback after terminal shutdown");
            try
            {
                registry.Register(new CommandDescriptor("p", "1", "x", "x",
                CommandKind.Action, 0, 0, "", (_, _) => Task.FromResult(MacroValue.Unit)));
                throw new Exception("mutated terminal registry");
            }
            catch (RegistryShutdownException) { }
            try { await registry.BeginMaintenanceAsync(); throw new Exception("maintenance after shutdown"); }
            catch (RegistryShutdownException) { }
            await registry.ShutdownAsync();
        });

        await check("Registry shutdown drains leases and rejects queued opt-in runs", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var compiled = Compile(registry, "log 'should-not-run'\n");
            using var held = registry.Acquire(registry.Snapshot());
            var waiting = new MacroRuntime().RunWithOptionsAsync(compiled, registry,
                new RecordingHost(), new MacroExecutionOptions { WaitForCapacity = true });
            await Until(() => registry.ActivitySnapshot().PendingAdmissionWaiters == 1);
            var drain = registry.ShutdownAsync();
            Require(!drain.IsCompleted, "live lease prevents unsafe unload");
            var refused = await waiting.WaitAsync(TimeSpan.FromSeconds(4));
            Require(refused.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN", "queue woken with terminal error");
            Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                "pending queue fully released");
            held.Dispose();
            await drain.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().ActiveSessions == 0, "all active sessions drained");
        });

        await check("Cancelling a registry shutdown wait never reopens admission", async () =>
        {
            var registry = new CommandRegistry();
            using var held = registry.Acquire(registry.Snapshot());
            using var token = new CancellationTokenSource();
            var shutdown = registry.ShutdownAsync(token.Token);
            token.Cancel();
            try { await shutdown; throw new Exception("shutdown cancellation ignored"); }
            catch (OperationCanceledException) { }
            Require(registry.ActivitySnapshot().IsShutdown &&
                registry.ActivitySnapshot().ActiveSessions == 1, "shutdown persists without stealing lease");
            held.Dispose();
            await registry.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Cooperative registry shutdown cancels active callback before release", async () =>
        {
            var registry = new CommandRegistry();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            registry.Register(Slow(entered));
            var compiled = Compile(registry, "shutdown_wait\n");
            var running = new MacroRuntime().RunAsync(compiled, registry, new RecordingHost());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await registry.ShutdownAndCancelAsync().WaitAsync(TimeSpan.FromSeconds(4));
            var result = await running.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.Status == MacroRunStatus.Cancelled &&
                registry.ActivitySnapshot().ActiveSessions == 0 &&
                registry.ActivitySnapshot().IsShutdown, "cancelled callback fully released");
            Require((await new MacroRuntime().RunAsync(compiled, registry, new RecordingHost()))
                .ErrorCode == "MM2-E-REGISTRY-SHUTDOWN", "subsequent run blocked");
        });

        await check("Terminal shutdown supersedes an active registry maintenance lease", async () =>
        {
            var registry = new CommandRegistry();
            using var update = await registry.BeginMaintenanceAsync();
            var closing = registry.ShutdownAsync();
            Require(!closing.IsCompleted && registry.ActivitySnapshot().MaintenanceActive &&
                registry.ActivitySnapshot().IsShutdown,
                "terminal state must wait for maintenance lease disposal");
            var snapshot = update.Snapshot();
            Require(snapshot.Revision == registry.Snapshot().Revision,
                "read-only snapshots remain available for shutdown diagnostics");
            try
            {
                update.TryApplyChanges(snapshot.Revision, new ProviderCatalogChanges(
                Array.Empty<IEnumerable<CommandDescriptor>>(),
                Array.Empty<IEnumerable<CommandDescriptor>>(), Array.Empty<string>()));
                throw new Exception("catalog modified during terminal shutdown");
            }
            catch (RegistryShutdownException) { }
            try { registry.AcknowledgeCleanupRecovery(); throw new Exception("reopened terminal registry"); }
            catch (RegistryShutdownException) { }
            update.Dispose();
            await closing.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                registry.ActivitySnapshot().IsShutdown, "dispose permits terminal drain but not reopening");
        });

        await check("Shutdown during pending maintenance cannot grant a stale update lease", async () =>
        {
            var registry = new CommandRegistry();
            using var active = registry.Acquire(registry.Snapshot());
            var pending = registry.BeginMaintenanceAsync();
            Require(!pending.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
                "maintenance must await running execution");
            var terminal = registry.ShutdownAsync();
            active.Dispose();
            try
            {
                using var stale = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("stale maintenance lease issued after shutdown");
            }
            catch (RegistryShutdownException) { }
            await terminal.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                registry.ActivitySnapshot().IsShutdown, "maintenance disposed before terminal completion");
        });

        await check("Registry shutdown waits for blocked catalog mutation and lease disposal", async () =>
        {
            var registry = new CommandRegistry();
            var update = await registry.BeginMaintenanceAsync();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            IEnumerable<CommandDescriptor> DelayedBatch()
            {
                entered.TrySetResult(true);
                release.Task.GetAwaiter().GetResult();
                yield return new CommandDescriptor("shutdown.plugin", "1", "c", "shutdown_pending",
                    CommandKind.Action, 0, 0, "", (_, _) => Task.FromResult(MacroValue.Unit));
            }
            var mutation = Task.Run(() => update.TryReplaceCatalog(
                update.Snapshot().Revision, new[] { DelayedBatch() }));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var closing = registry.ShutdownAsync();
            Require(!closing.IsCompleted, "in-flight catalog mutation holds maintenance window");
            var dispose = Task.Run(() => update.Dispose());
            Require(!closing.IsCompleted, "dispose must await mutation lock");
            release.TrySetResult(true);
            try
            {
                await mutation.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("shutdown permitted catalog mutation");
            }
            catch (RegistryShutdownException) { }
            await dispose.WaitAsync(TimeSpan.FromSeconds(4));
            await closing.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.Snapshot().Commands.All(x => x.SourceName != "shutdown_pending"),
                "no catalog changes after terminal admission closure");
        });

        await check("Cancelled shutdown wait still holds maintenance drain barrier", async () =>
        {
            var registry = new CommandRegistry();
            using var update = await registry.BeginMaintenanceAsync();
            using var token = new CancellationTokenSource();
            var cancelled = registry.ShutdownAsync(token.Token);
            token.Cancel();
            try
            {
                await cancelled.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("shutdown observer cancellation ignored");
            }
            catch (OperationCanceledException) { }
            var following = registry.ShutdownAsync();
            Require(!following.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
                "cancelled observer cannot declare unload safe");
            update.Dispose();
            await following.WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Registry shutdown remains permanent after simultaneous callers", async () =>
        {
            var registry = new CommandRegistry();
            using var active = registry.Acquire(registry.Snapshot());
            var a = registry.ShutdownAsync();
            var b = registry.ShutdownAsync();
            Require(!a.IsCompleted && !b.IsCompleted, "both wait on the same active session");
            active.Dispose();
            await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().IsShutdown, "terminal state persists");
            try
            {
                registry.Acquire(registry.Snapshot());
                throw new Exception("terminal registry lease admitted");
            }
            catch (RegistryShutdownException) { }
        });

        await check("MacroExt terminal shutdown drains unleased asynchronous callbacks", async () =>
        {
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.OnWaitAsync += (_, _) => { entered.TrySetResult(true); return release.Task; };
            var callback = host.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var shutdown = host.ShutdownAsync();
            Require(!shutdown.IsCompleted, "pending direct callback prevents unload");
            release.TrySetResult(true);
            await callback.WaitAsync(TimeSpan.FromSeconds(4));
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(host.AdmissionSnapshot.IsShutdown && host.TryAcquireSession() == null,
                "physical host terminal admission");
            try
            {
                await host.WaitAsync(TimeSpan.Zero, CancellationToken.None);
                throw new Exception("terminal wait callback accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("callbacks are closed")) { }
        });

        await check("MacroExt cancelled shutdown wait keeps physical host terminal", async () =>
        {
            var host = new MacroExtEventHost();
            using var active = host.TryAcquireSession()
                ?? throw new InvalidOperationException("session not acquired");
            using var cancel = new CancellationTokenSource();
            var shutdown = host.ShutdownAsync(cancel.Token);
            cancel.Cancel();
            try { await shutdown; throw new Exception("cancelled waiter continued"); }
            catch (OperationCanceledException) { }
            Require(host.AdmissionSnapshot.IsShutdown && host.TryAcquireSession() == null,
                "cancelled waiter did not reopen physical admission");
            active.Dispose();
            await host.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("MacroExt terminal shutdown waits for synchronous text callback", async () =>
        {
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            host.OnTypeText += _ =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult(true);
                release.Task.GetAwaiter().GetResult();
            };
            var pending = Task.Run(() => host.TypeAsync("work", CancellationToken.None));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var shutdown = host.ShutdownAsync();
            Require(!shutdown.IsCompleted, "in-flight direct input prevents unload");
            release.TrySetResult(true);
            await pending.WaitAsync(TimeSpan.FromSeconds(4));
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            try
            {
                await host.TypeAsync("forbidden", CancellationToken.None);
                throw new Exception("callback admitted after finalization");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("closed")) { }
            Require(calls == 1, "no second plugin callback");
        });

        await check("MacroExt shutdown permits pending key release then finalizes permanently", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnSendKeyboardKey += (keys, action) => trace.Add(string.Join("+", keys) + ":" + action);
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            Require(host.HasPotentiallyHeldInput, "held key journal");
            try { await host.ShutdownAsync(); throw new Exception("unsafe unload granted"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("recovery required")) { }
            await host.CleanupAsync(CancellationToken.None);
            await host.ShutdownAsync();
            Require(trace.SequenceEqual(new[] { "Ctrl:down", "Ctrl:up" }), "key released exactly once");
            try
            {
                await host.CleanupAsync(CancellationToken.None);
                throw new Exception("post-finalization callback entered");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("closed")) { }
            Require(trace.Count == 2 && !host.HasPotentiallyHeldInput,
                "no callback after final shutdown");
        });

        await check("MacroExt shutdown rejects pending mouse button and allows recovery", async () =>
        {
            var host = new MacroExtEventHost();
            var trace = new List<string>();
            host.OnMouseMove += (_, _) => { };
            host.OnSendMouseKey += (_, action) =>
            {
                trace.Add(action);
                if (action == "click") throw new InvalidOperationException("partial mouse click");
            };
            try
            {
                await host.MouseClickAsync(1, 2, CancellationToken.None);
                throw new Exception("partial click did not fail");
            }
            catch (InvalidOperationException ex) when (ex.Message == "partial mouse click") { }
            try { await host.ShutdownAsync(); throw new Exception("pending mouse release ignored"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("recovery required")) { }
            await host.CleanupAsync(CancellationToken.None);
            await host.ShutdownAsync();
            Require(trace.SequenceEqual(new[] { "click", "up" }) &&
                !host.HasPotentiallyHeldInput, "physical button release verified");
        });
        await check("Coordinated provider shutdown drains registry and direct host callbacks", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var macroEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var macroRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var directEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var directRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            registry.Register(new CommandDescriptor("coordinated.plugin", "1", "hold", "hold",
                CommandKind.Action, 0, 0, "", async (_, _) =>
                {
                    macroEntered.TrySetResult(true);
                    await macroRelease.Task;
                    return MacroValue.Unit;
                }));
            host.OnWaitAsync += (_, _) =>
            {
                directEntered.TrySetResult(true);
                return directRelease.Task;
            };
            var compiled = Compile(registry, "hold\n");
            var macro = new MacroRuntime().RunAsync(compiled, registry, host);
            await macroEntered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var direct = host.WaitAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            await directEntered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var stop = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                "both gates closed before coordinated wait");
            Require(!stop.IsCompleted, "unload must await both effect lifetimes");
            macroRelease.TrySetResult(true);
            Require((await macro.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed,
                "existing macro finishes without forced cancellation");
            Require(!stop.IsCompleted, "direct callback independently blocks unload");
            directRelease.TrySetResult(true);
            await direct.WaitAsync(TimeSpan.FromSeconds(4));
            await stop.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().ActiveSessions == 0 &&
                host.AdmissionSnapshot.ActiveSessions == 0, "both lifetimes drained");
            var refused = await new MacroRuntime().RunAsync(compiled, registry, host);
            Require(refused.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN", "no late provider callback");
        });

        await check("Coordinated terminal shutdown waits for exclusive catalog and physical host maintenance", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            var stopping = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                "both admission gates closed synchronously");
            Require(registry.ActivitySnapshot().MaintenanceActive &&
                host.AdmissionSnapshot.IsInMaintenance && !stopping.IsCompleted,
                "zero running macros is not safe while an update lease is live");
            try
            {
                update.TryReplaceCatalog(update.Snapshot().Revision,
                    Array.Empty<IEnumerable<CommandDescriptor>>());
                throw new Exception("terminal shutdown allowed catalog replacement");
            }
            catch (RegistryShutdownException) { }
            update.Dispose();
            await stopping.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance &&
                registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                "both maintenance gates released before unload completion");
            Require(host.TryAcquireSession() == null, "terminal host remains closed");
        });

        await check("Coordinated cancelled observer cannot certify active provider update", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            using var cancellation = new CancellationTokenSource();
            var interrupted = MacroExtProviderShutdown.ShutdownAsync(registry, host, cancellation.Token);
            cancellation.Cancel();
            try
            {
                await interrupted.WaitAsync(TimeSpan.FromSeconds(4));
                throw new Exception("cancelled observer unexpectedly certified provider unload");
            }
            catch (OperationCanceledException) { }
            var stillClosing = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            Require(!stillClosing.IsCompleted && registry.ActivitySnapshot().MaintenanceActive &&
                host.AdmissionSnapshot.IsInMaintenance, "cancelled wait never bypasses either maintenance gate");
            update.Dispose();
            await stillClosing.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                "terminal state persists after observing cancellation");
        });

        await check("Coordinated provider cancellation drains before terminal unload", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            registry.Register(Slow(entered));
            var compiled = Compile(registry, "shutdown_wait\n");
            var running = new MacroRuntime().RunAsync(compiled, registry, host);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await MacroExtProviderShutdown.ShutdownAndCancelAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
            Require((await running.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                "shutdown cancellation reached active macro");
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown &&
                host.AdmissionSnapshot.ActiveSessions == 0, "both gates permanently drained");
        });

    }
}
