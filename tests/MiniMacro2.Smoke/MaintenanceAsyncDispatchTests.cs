using System.Collections.Generic;
using System.Threading;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Async cancellation fan-out must not strand other providers behind one host callback.</summary>
internal static class MaintenanceAsyncDispatchTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Maintenance cancellation returns asynchronously while a host registration blocks", async () =>
        {
            var started = Signal();
            var callbackEntered = Signal();
            var release = Signal();
            var registry = new CommandRegistry();
            registry.Register(Action("hold", async token =>
            {
                using var registration = token.Register(() =>
                {
                    callbackEntered.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }));
            var program = Compile("hold\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new NoEffectHost());
            await Wait(started.Task);
            // A separate caller thread keeps a regression from hanging the test runner.
            var invoked = new TaskCompletionSource<Task<CommandCatalogMaintenance>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(() =>
            {
                try { invoked.TrySetResult(registry.BeginMaintenanceAndCancelAsync()); }
                catch (Exception ex) { invoked.TrySetException(ex); }
            });
            try
            {
                var maintenance = await Wait(invoked.Task);
                await Wait(callbackEntered.Task);
                Require(!maintenance.IsCompleted && registry.ActivitySnapshot().ActiveSessions == 1,
                    "blocked cancellation registration cannot authorize provider unload");
                var refused = await new MacroRuntime().RunAsync(program, registry, new NoEffectHost());
                Require(refused.ErrorCode == "MM2-E-CATALOG-MAINTENANCE",
                    "admission stays closed during cancellation callback");
                release.TrySetResult(true);
                using var permit = await Wait(maintenance);
                Require((await Wait(running)).Status == MacroRunStatus.Cancelled &&
                    registry.ActivitySnapshot().ActiveSessions == 0, "callback and cleanup fully drained");
            }
            finally { release.TrySetResult(true); }
        });

        await check("One blocked cancellation callback cannot starve a second active session", async () =>
        {
            var firstStarted = Signal();
            var secondStarted = Signal();
            var firstEntered = Signal();
            var releaseFirst = Signal();
            var registry = new CommandRegistry();
            registry.RegisterProvider(new[]
            {
                Action("first", async token =>
                {
                    using var registration = token.Register(() =>
                    {
                        firstEntered.TrySetResult(true);
                        releaseFirst.Task.GetAwaiter().GetResult();
                    });
                    firstStarted.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                }),
                Action("second", async token =>
                {
                    secondStarted.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                })
            });
            var first = new MacroRuntime().RunAsync(Compile("first\n", registry), registry, new NoEffectHost());
            var second = new MacroRuntime().RunAsync(Compile("second\n", registry), registry, new NoEffectHost());
            await Wait(firstStarted.Task);
            await Wait(secondStarted.Task);
            var maintenance = registry.BeginMaintenanceAndCancelAsync();
            try
            {
                await Wait(firstEntered.Task);
                Require((await Wait(second)).Status == MacroRunStatus.Cancelled,
                    "second session receives cancellation independently");
                Require(!maintenance.IsCompleted && registry.ActivitySnapshot().ActiveSessions >= 1,
                    "blocked first session still prevents unload");
            }
            finally { releaseFirst.TrySetResult(true); }
            using var permit = await Wait(maintenance);
            Require((await Wait(first)).Status == MacroRunStatus.Cancelled &&
                registry.ActivitySnapshot().ActiveSessions == 0, "all callbacks drained");
        });

        await check("Cancelled maintenance wait returns without granting unload while callback is blocked", async () =>
        {
            var started = Signal();
            var entered = Signal();
            var release = Signal();
            var registry = new CommandRegistry();
            registry.Register(Action("hold", async token =>
            {
                using var registration = token.Register(() =>
                {
                    entered.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }));
            var running = new MacroRuntime().RunAsync(Compile("hold\n", registry), registry, new NoEffectHost());
            await Wait(started.Task);
            using var stopWaiting = new CancellationTokenSource();
            var maintenance = registry.BeginMaintenanceAndCancelAsync(stopWaiting.Token);
            try
            {
                await Wait(entered.Task);
                stopWaiting.Cancel();
                try
                {
                    using var forbidden = await Wait(maintenance);
                    throw new InvalidOperationException("unload permit granted after cancelled wait");
                }
                catch (OperationCanceledException) { }
                Require(!registry.ActivitySnapshot().MaintenanceActive &&
                    registry.ActivitySnapshot().ActiveSessions == 1, "cancelled wait never drains callback");
                try
                {
                    registry.RemoveProvider("async.plugin");
                    throw new InvalidOperationException("unsafe unload admitted");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("active")) { }
            }
            finally { release.TrySetResult(true); }
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled, "run cancels after callback release");
            registry.RemoveProvider("async.plugin");
            Require(registry.Snapshot().Commands.Count == 0, "unload possible only after drain");
        });

        await check("Maintenance intent blocks a late host grant while another callback is stalled", async () =>
        {
            var entered = Signal();
            var release = Signal();
            var started = Signal();
            var registry = new CommandRegistry();
            registry.Register(Action("blocked", async token =>
            {
                using var registration = token.Register(() =>
                {
                    entered.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }));
            var running = new MacroRuntime().RunAsync(Compile("blocked\n", registry), registry,
                new NoEffectHost());
            await Wait(started.Task);
            var host = new DelayedAdmissionHost();
            var late = new MacroRuntime().RunWithOptionsAsync(Compile("log \"no-effect\"\n", registry),
                registry, host, new MacroExecutionOptions { WaitForHostCapacity = true });
            await Wait(host.Started.Task);
            var maintenance = registry.BeginMaintenanceAndCancelAsync();
            try
            {
                // A noncooperative host can grant immediately, before the
                // dispatcher has entered all CancellationToken callbacks.
                host.Complete();
                var result = await Wait(late);
                Require(result.Status == MacroRunStatus.Cancelled && host.LogCount == 0
                    && host.Gate.Snapshot().ActiveSessions == 0,
                    "synchronous intent prevents effects even with delayed callback dispatch");
                await Wait(entered.Task);
                Require(!maintenance.IsCompleted, "blocked callback still prevents unload");
            }
            finally { release.TrySetResult(true); }
            using var permit = await Wait(maintenance);
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled
                && registry.ActivitySnapshot().ActiveSessions == 0
                && !registry.ActivitySnapshot().UnsafeCleanup,
                "both sessions drain before safe provider maintenance");
        });

        await check("Faulting cancellation callback cannot suppress cancellation of other sessions", async () =>
        {
            var firstStarted = Signal();
            var secondStarted = Signal();
            var registry = new CommandRegistry();
            registry.RegisterProvider(new[]
            {
                Action("fault", async token =>
                {
                    using var registration = token.Register(() =>
                        throw new InvalidOperationException("private callback secret"));
                    firstStarted.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                }),
                Action("normal", async token =>
                {
                    secondStarted.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token);
                })
            });
            var first = new MacroRuntime().RunAsync(Compile("fault\n", registry), registry, new NoEffectHost());
            var second = new MacroRuntime().RunAsync(Compile("normal\n", registry), registry, new NoEffectHost());
            await Wait(firstStarted.Task);
            await Wait(secondStarted.Task);
            try
            {
                using var forbidden = await Wait(registry.BeginMaintenanceAndCancelAsync());
                throw new InvalidOperationException("unsafe unload lease granted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cancellation callback failed"))
            {
                Require(!ex.Message.Contains("private"), "callback exception detail redacted");
            }
            Require((await Wait(first)).Status == MacroRunStatus.Cancelled &&
                (await Wait(second)).Status == MacroRunStatus.Cancelled,
                "both sessions cancelled even though one callback threw");
            Require(registry.ActivitySnapshot().ActiveSessions == 0 &&
                !registry.ActivitySnapshot().MaintenanceActive, "failed maintenance releases admission gate");
            Require(registry.ActivitySnapshot().UnsafeCleanup,
                "faulted cancellation callback quarantines catalog after drain");
            var refused = await new MacroRuntime().RunAsync(Compile("normal\n", registry), registry,
                new NoEffectHost());
            Require(refused.ErrorCode == "MM2-E-HOST-RECOVERY", "new run blocked until host recovery");
            try
            {
                registry.RemoveProvider("async.plugin");
                throw new InvalidOperationException("unsafe unload admitted after callback failure");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("recovery")) { }
            registry.AcknowledgeCleanupRecovery();
            registry.RemoveProvider("async.plugin");
            Require(registry.Snapshot().Commands.Count == 0, "unload after explicit host recovery");
        });
        await check("Abandoned maintenance wait still quarantines later callback failure", async () =>
        {
            var started = Signal();
            var entered = Signal();
            var release = Signal();
            var registry = new CommandRegistry();
            registry.Register(Action("fault_after_wait", async token =>
            {
                using var registration = token.Register(() =>
                {
                    entered.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                    throw new InvalidOperationException("sensitive callback text");
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }));
            var program = Compile("fault_after_wait\n", registry);
            var running = new MacroRuntime().RunAsync(program, registry, new NoEffectHost());
            await Wait(started.Task);
            using var waitCancellation = new CancellationTokenSource();
            var maintenance = registry.BeginMaintenanceAndCancelAsync(waitCancellation.Token);
            try
            {
                await Wait(entered.Task);
                waitCancellation.Cancel();
                try
                {
                    using var unexpected = await Wait(maintenance);
                    throw new InvalidOperationException("cancelled wait granted unload permit");
                }
                catch (OperationCanceledException) { }
                Require(registry.ActivitySnapshot().ActiveSessions == 1,
                    "host callback remains leased after cancelled wait");
            }
            finally { release.TrySetResult(true); }
            Require((await Wait(running)).Status == MacroRunStatus.Cancelled,
                "faulting callback does not alter cancellation result");
            for (int attempt = 0; attempt != 100 &&
                !registry.ActivitySnapshot().UnsafeCleanup; attempt++)
                await Task.Delay(10);
            Require(registry.ActivitySnapshot().UnsafeCleanup,
                "asynchronous callback failure must latch unsafe cleanup even without a waiter");
            try
            {
                using var forbidden = await registry.BeginMaintenanceAsync();
                throw new InvalidOperationException("unsafe second maintenance admitted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("recovery")) { }
            registry.AcknowledgeCleanupRecovery();
            using var safe = await Wait(registry.BeginMaintenanceAsync());
        });

        await check("Repeated maintenance cancellation cannot bypass a still-blocked callback", async () =>
        {
            var started = Signal();
            var entered = Signal();
            var release = Signal();
            var registry = new CommandRegistry();
            registry.Register(Action("twice", async token =>
            {
                using var registration = token.Register(() =>
                {
                    entered.TrySetResult(true);
                    release.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }));
            var running = new MacroRuntime().RunAsync(Compile("twice\n", registry), registry,
                new NoEffectHost());
            await Wait(started.Task);
            using var stopFirstWait = new CancellationTokenSource();
            var first = registry.BeginMaintenanceAndCancelAsync(stopFirstWait.Token);
            try
            {
                await Wait(entered.Task);
                stopFirstWait.Cancel();
                try
                {
                    using var forbidden = await Wait(first);
                    throw new InvalidOperationException("aborted maintenance granted permit");
                }
                catch (OperationCanceledException) { }
                var second = registry.BeginMaintenanceAndCancelAsync();
                Require(!second.IsCompleted, "second attempt cannot bypass first callback");
                Require(registry.ActivitySnapshot().ActiveSessions == 1,
                    "callback still owns registry session lease");
                release.TrySetResult(true);
                using var permitted = await Wait(second);
                Require((await Wait(running)).Status == MacroRunStatus.Cancelled &&
                    registry.ActivitySnapshot().ActiveSessions == 0,
                    "both cancellation attempts drain before permit");
            }
            finally { release.TrySetResult(true); }
        });
    }

    private static CommandDescriptor Action(string name, Func<CancellationToken, Task> callback)
        => new CommandDescriptor("async.plugin", "1", name, name, CommandKind.Action,
            0, 0, "", async (args, token) =>
            {
                await callback(token);
                return MacroValue.Unit;
            });

    private static CompiledProgram Compile(string source, CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile(source, registry);
        Require(result.Success && result.Program != null, "compile");
        return result.Program!;
    }

    private static TaskCompletionSource<bool> Signal()
        => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task<T> Wait<T>(Task<T> task)
        => await task.WaitAsync(TimeSpan.FromSeconds(5));

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class NoEffectHost : IExecutionHost, IExecutionCleanup
    {
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken token) => Task.CompletedTask;
    }
}
