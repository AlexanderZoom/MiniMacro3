using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Public Core-only proof that synchronous host registrations do not block maintenance admission.</summary>
internal static class CoreConsumerCancellationDispatchChecks
{
    internal static async Task RunAsync()
    {
        var started = Signal();
        var callbackEntered = Signal();
        var releaseCallback = Signal();
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("consumer.dispatch", "1", "wait", "external_wait",
            CommandKind.Action, 0, 0, "", async (args, token) =>
            {
                using var registration = token.Register(() =>
                {
                    callbackEntered.TrySetResult(true);
                    releaseCallback.Task.GetAwaiter().GetResult();
                });
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return MacroValue.Unit;
            }));
        var compiled = new MacroCompiler().Compile("external_wait\n", registry);
        Require(compiled.Success && compiled.Program != null, "compile Core-only async maintenance fixture");
        var running = new MacroRuntime().RunAsync(compiled.Program!, registry, new QuietHost());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var invoked = new TaskCompletionSource<Task<CommandCatalogMaintenance>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() =>
        {
            try { invoked.TrySetResult(registry.BeginMaintenanceAndCancelAsync()); }
            catch (Exception ex) { invoked.TrySetException(ex); }
        });
        try
        {
            var maintenance = await invoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!maintenance.IsCompleted && registry.ActivitySnapshot().ActiveSessions == 1,
                "Core-only unload waits for synchronous host cancellation callback");
            releaseCallback.TrySetResult(true);
            using var permit = await maintenance.WaitAsync(TimeSpan.FromSeconds(5));
            Require((await running.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Cancelled,
                "Core-only cancellation status preserved");
            Require(registry.ActivitySnapshot().ActiveSessions == 0,
                "Core-only callback lifetime drained");
        }
        finally { releaseCallback.TrySetResult(true); }

        // A third-party host must not be allowed to unload providers after a
        // cancellation registration throws, even if all runtime leases drain.
        var broken = new CommandRegistry();
        var startedFault = Signal();
        broken.Register(new CommandDescriptor("consumer.fault", "1", "wait", "external_fault",
            CommandKind.Action, 0, 0, "", async (args, token) =>
            {
                using var registration = token.Register(() =>
                    throw new InvalidOperationException("untrusted callback secret"));
                startedFault.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return MacroValue.Unit;
            }));
        var built = new MacroCompiler().Compile("external_fault\n", broken);
        Require(built.Success && built.Program != null, "compile failed callback fixture");
        var faultRun = new MacroRuntime().RunAsync(built.Program!, broken, new QuietHost());
        await startedFault.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            using var unexpected = await broken.BeginMaintenanceAndCancelAsync()
                .WaitAsync(TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("faulting callback granted unload permit");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("cancellation callback failed"))
        {
            Require(!ex.Message.Contains("secret"), "Core-only diagnostic redacts callback secrets");
        }
        Require((await faultRun.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Cancelled,
            "callback fault does not erase runtime cancellation");
        Require(broken.ActivitySnapshot().UnsafeCleanup, "Core-only callback failure quarantined");
        var blocked = await new MacroRuntime().RunAsync(built.Program!, broken, new QuietHost());
        Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY", "Core-only new run denied");
        broken.AcknowledgeCleanupRecovery();
        broken.RemoveProvider("consumer.fault");
        Require(broken.Snapshot().Commands.Count == 0, "Core-only explicit recovery permits unload");
    }

    private static TaskCompletionSource<bool> Signal()
        => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class QuietHost : IExecutionHost, IExecutionCleanup
    {
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken token) => Task.CompletedTask;
    }
}
