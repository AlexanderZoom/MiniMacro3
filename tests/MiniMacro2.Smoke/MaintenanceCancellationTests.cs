using System.Collections.Generic;
using System.Threading;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Real asynchronous provider-unload gates, without FastFingers or physical input.</summary>
internal static class MaintenanceCancellationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Maintenance cancellation stops an active callback before unload", async () =>
        {
            var started = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var program = Compile("hold\nlog 'unreachable'\n", registry);
            var host = new ProbeHost();
            var running = new MacroRuntime().RunAsync(program, registry, host);
            await Wait(started.Task);
            using (var lease = await Wait(registry.BeginMaintenanceAndCancelAsync()))
            {
                var stopped = await Wait(running);
                Require(stopped.Status == MacroRunStatus.Cancelled &&
                    stopped.ErrorCode == "MM2-E-CANCELLED", "maintenance must be cancellation, not time budget");
                Require(host.CleanupCalls == 1 && host.LogCalls == 0, "cleanup before unload; no later effects");
                Require(registry.ActivitySnapshot().ActiveSessions == 0, "all callbacks drained");
            }
            var next = await new MacroRuntime().RunAsync(Compile("log 'ready'\n", registry), registry, host);
            Require(next.Status == MacroRunStatus.Completed && host.LogCalls == 1,
                "admission resumes after maintenance lease disposal");
        });

        await check("Maintenance cancellation waits for cleanup and bars new sessions", async () =>
        {
            var started = Signal();
            var cleanupEntered = Signal();
            var cleanupRelease = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var program = Compile("hold\n", registry);
            var host = new ProbeHost
            {
                CleanupHook = () =>
                {
                    cleanupEntered.TrySetResult(true);
                    return cleanupRelease.Task;
                }
            };
            var running = new MacroRuntime().RunAsync(program, registry, host);
            await Wait(started.Task);
            var maintenance = registry.BeginMaintenanceAndCancelAsync();
            await Wait(cleanupEntered.Task);
            Require(!maintenance.IsCompleted && registry.ActivitySnapshot().ActiveSessions == 1,
                "no unload permit while cleanup is pending");
            var blocked = await new MacroRuntime().RunAsync(program, registry, new ProbeHost());
            Require(blocked.ErrorCode == "MM2-E-CATALOG-MAINTENANCE", "admission is closed");
            try
            {
                registry.Register(Action("other"));
                throw new InvalidOperationException("mutation was admitted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("maintenance")) { }
            cleanupRelease.SetResult(true);
            using var lease = await Wait(maintenance);
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled, "cancel result after cleanup");
            Require(host.CleanupCalls == 1 && registry.ActivitySnapshot().ActiveSessions == 0,
                "cleanup drained before exclusive lease");
        });

        await check("Maintenance cancels concurrent sessions without cross-host effects", async () =>
        {
            int entered = 0;
            var both = Signal();
            var registry = Registry(async token =>
            {
                if (Interlocked.Increment(ref entered) == 2) both.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var program = Compile("hold\n", registry);
            var host1 = new ProbeHost();
            var host2 = new ProbeHost();
            var first = new MacroRuntime().RunAsync(program, registry, host1);
            var second = new MacroRuntime().RunAsync(program, registry, host2);
            await Wait(both.Task);
            using var lease = await Wait(registry.BeginMaintenanceAndCancelAsync());
            Require((await Wait(first)).Status == MacroRunStatus.Cancelled &&
                (await Wait(second)).Status == MacroRunStatus.Cancelled, "both cancelled");
            Require(host1.CleanupCalls == 1 && host2.CleanupCalls == 1 &&
                registry.ActivitySnapshot().ActiveSessions == 0, "both hosts cleaned and drained");
        });

        await check("Cancelled maintenance request does not close admission or cancel runs", async () =>
        {
            var started = Signal();
            var finish = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await finish.Task.WaitAsync(token);
            });
            var program = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new ProbeHost());
            await Wait(started.Task);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                await registry.BeginMaintenanceAndCancelAsync(cancelled.Token);
                throw new InvalidOperationException("cancelled maintenance accepted");
            }
            catch (OperationCanceledException) { }
            Require(!registry.ActivitySnapshot().MaintenanceActive && !running.IsCompleted,
                "existing session is not cancelled by a rejected request");
            finish.SetResult(true);
            Require((await Wait(running)).Status == MacroRunStatus.Completed, "session continues normally");
        });

        await check("Timed-out maintenance wait cannot unload a noncooperative callback", async () =>
        {
            var started = Signal();
            var release = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                // Deliberately ignore the cancellation signal until host completes its effect.
                await release.Task;
            });
            var program = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new ProbeHost());
            await Wait(started.Task);
            using var stopWaiting = new CancellationTokenSource();
            var maintenance = registry.BeginMaintenanceAndCancelAsync(stopWaiting.Token);
            Require(!maintenance.IsCompleted, "host callback cannot be forcibly abandoned");
            stopWaiting.Cancel();
            try
            {
                await Wait(maintenance);
                throw new InvalidOperationException("unsafe lease granted");
            }
            catch (OperationCanceledException) { }
            Require(registry.ActivitySnapshot().ActiveSessions == 1 &&
                !registry.ActivitySnapshot().MaintenanceActive, "wait cancelled, session still leased");
            try
            {
                registry.RemoveProvider("maintenance.plugin");
                throw new InvalidOperationException("unsafe provider unload");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("active")) { }
            release.SetResult(true);
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled,
                "late cooperative completion still respects maintenance cancellation");
            registry.RemoveProvider("maintenance.plugin");
            Require(registry.Snapshot().Commands.Count == 0, "unload allowed only after drain");
        });

        await check("Cooperative unload invalidates old compiled callback and installs replacement", async () =>
        {
            var started = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var oldProgram = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(oldProgram, registry, new ProbeHost());
            await Wait(started.Task);
            using (var maintenance = await Wait(registry.BeginMaintenanceAndCancelAsync()))
            {
                Require((await Wait(running)).Status == MacroRunStatus.Cancelled, "old callback drained");
                var revision = maintenance.Snapshot().Revision;
                Require(maintenance.TryReplaceCatalog(revision, new[] { new[] { Action("replacement") } }),
                    "atomic replacement under exclusive lease");
            }
            var stale = await new MacroRuntime().RunAsync(oldProgram, registry, new ProbeHost());
            Require(stale.Status == MacroRunStatus.CatalogMismatch, "stale callback cannot be invoked");
            var host = new ProbeHost();
            var current = await new MacroRuntime().RunAsync(Compile("replacement\n", registry), registry, host);
            Require(current.Status == MacroRunStatus.Completed, "replacement executes after unload");
        });

        await check("Legacy maintenance remains opt-in and does not cancel callbacks", async () =>
        {
            var started = Signal();
            var release = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await release.Task.WaitAsync(token);
            });
            var program = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new ProbeHost());
            await Wait(started.Task);
            var maintenance = registry.BeginMaintenanceAsync();
            Require(!maintenance.IsCompleted && !running.IsCompleted, "legacy wait is not auto-cancel");
            release.SetResult(true);
            using var lease = await Wait(maintenance);
            Require((await Wait(running)).Status == MacroRunStatus.Completed, "legacy session completes");
        });

        await check("Cancellation callback fault cannot grant an unsafe unload lease", async () =>
        {
            var started = Signal();
            var registry = Registry(async token =>
            {
                using var registration = token.Register(() => throw new InvalidOperationException("private callback detail"));
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var host = new ProbeHost();
            var running = new MacroRuntime().RunAsync(Compile("hold\n", registry), registry, host);
            await Wait(started.Task);
            try
            {
                using var lease = await Wait(registry.BeginMaintenanceAndCancelAsync());
                throw new InvalidOperationException("unsafe unload permit granted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cancellation callback failed"))
            {
                Require(!ex.Message.Contains("private"), "callback error redacted");
            }
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled &&
                host.CleanupCalls == 1 && !registry.ActivitySnapshot().MaintenanceActive,
                "sessions drain before failed maintenance returns and gate reopens");
        });

        await check("Recovery cannot be acknowledged while provider callback remains active", async () =>
        {
            var started = Signal();
            var release = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await release.Task;
            });
            var running = new MacroRuntime().RunAsync(Compile("hold\n", registry), registry, new ProbeHost());
            await Wait(started.Task);
            try
            {
                registry.AcknowledgeCleanupRecovery();
                throw new InvalidOperationException("recovery admitted during callback");
            }
            catch (InvalidOperationException ex) when (
                ex.Message.Contains("sessions, waiters or maintenance", StringComparison.Ordinal))
            { }
            Require(registry.ActivitySnapshot().ActiveSessions == 1,
                "rejected recovery leaves the running callback registered");
            release.SetResult(true);
            Require((await Wait(running)).Status == MacroRunStatus.Completed, "callback completed normally");
        });

        await check("Synchronous cancellation callbacks must finish before unload permit", async () =>
        {
            var started = Signal();
            var callbackEntered = Signal();
            var releaseCallback = Signal();
            var releaseRun = Signal();
            CancellationTokenRegistration registration = default;
            var registry = Registry(async token =>
            {
                registration = token.Register(() =>
                {
                    callbackEntered.TrySetResult(true);
                    releaseCallback.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await releaseRun.Task;
            });
            var program = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new ProbeHost());
            await Wait(started.Task);
            var maintenance = Task.Run(() => registry.BeginMaintenanceAndCancelAsync());
            try
            {
                await Wait(callbackEntered.Task);
                releaseRun.TrySetResult(true);
                // A run can finish while a cancellation callback is still on
                // another thread. Neither event may authorize provider unload.
                await Task.Delay(30);
                Require(!maintenance.IsCompleted && registry.ActivitySnapshot().ActiveSessions != 0,
                    "synchronous cancellation callback still owns provider lifetime");
            }
            finally { releaseCallback.TrySetResult(true); }
            using var permit = await Wait(maintenance);
            var result = await Wait(running);
            Require(result.Status == MacroRunStatus.Cancelled &&
                registry.ActivitySnapshot().ActiveSessions == 0, "callback and run fully drained");
            registration.Dispose();
        });

        await check("Maintenance cancellation does not relabel cleanup failure as success", async () =>
        {
            var started = Signal();
            var registry = Registry(async token =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            });
            var host = new ProbeHost { FailCleanup = true };
            var running = new MacroRuntime().RunAsync(Compile("hold\n", registry), registry, host);
            await Wait(started.Task);
            try
            {
                using var forbidden = await Wait(registry.BeginMaintenanceAndCancelAsync());
                throw new InvalidOperationException("unsafe unload granted after failed cleanup");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            var result = await Wait(running);
            Require(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-CLEANUP" &&
                !result.ErrorMessage.Contains("private"), "cleanup safety failure takes precedence");
            Require(registry.ActivitySnapshot().UnsafeCleanup && !registry.ActivitySnapshot().MaintenanceActive,
                "registry quarantined and maintenance gate reopened");
            try
            {
                registry.RemoveProvider("maintenance.plugin");
                throw new InvalidOperationException("unsafe removal admitted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            registry.AcknowledgeCleanupRecovery();
            Require(!registry.ActivitySnapshot().UnsafeCleanup, "explicit host recovery clears quarantine");
            using var recovered = await Wait(registry.BeginMaintenanceAsync());
            Require(recovered.Snapshot().Commands.Count == 1, "catalog remains unchanged after unsafe cleanup");
        });
    }

    private static CommandRegistry Registry(Func<CancellationToken, Task> callback)
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("maintenance.plugin", "1", "hold", "hold",
            CommandKind.Action, 0, 0, "", async (args, token) =>
            {
                await callback(token);
                return MacroValue.Unit;
            }));
        return registry;
    }

    private static CommandDescriptor Action(string name)
        => new CommandDescriptor("maintenance.plugin", "2", name, name, CommandKind.Action,
            0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit));

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var compiled = new MacroCompiler().Compile(source, registry);
        Require(compiled.Success && compiled.Program != null,
            "compile: " + string.Join(";", compiled.Diagnostics));
        return compiled.Program!;
    }

    private static TaskCompletionSource<bool> Signal()
        => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<T> Wait<T>(Task<T> task)
        => await task.WaitAsync(TimeSpan.FromSeconds(5));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ProbeHost : IExecutionHost, IExecutionCleanup
    {
        internal int LogCalls;
        internal int CleanupCalls;
        internal bool FailCleanup;
        internal Func<Task>? CleanupHook;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            LogCalls++;
            return Task.CompletedTask;
        }
        public async Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            if (CleanupHook != null) await CleanupHook();
            if (FailCleanup) throw new InvalidOperationException("private cleanup detail");
        }
    }
}
