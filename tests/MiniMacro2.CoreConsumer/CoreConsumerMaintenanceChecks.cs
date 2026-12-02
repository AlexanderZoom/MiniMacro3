using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Independent consumer verifies opt-in cooperative plugin shutdown via public Core API.</summary>
internal static class CoreConsumerMaintenanceChecks
{
    internal static async Task RunAsync()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("external.plugin", "1", "hold", "external_hold",
            CommandKind.Action, 0, 0, "", async (args, token) =>
            {
                started.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, token);
                return MacroValue.Unit;
            }));
        var compilation = new MacroCompiler().Compile("external_hold\n", registry);
        Require(compilation.Success && compilation.Program != null, "Core-only compile");
        var host = new ConsumerCleanupHost(cleanupEntered, releaseCleanup);
        var running = new MacroRuntime().RunAsync(compilation.Program!, registry, host);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var maintenance = registry.BeginMaintenanceAndCancelAsync();
        await cleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Require(!maintenance.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
            "Core-only unload waits for host cleanup");
        var refused = await new MacroRuntime().RunAsync(compilation.Program!, registry, new ConsumerCleanupHost());
        Require(refused.ErrorCode == "MM2-E-CATALOG-MAINTENANCE", "Core-only admission closed");
        releaseCleanup.TrySetResult(true);
        using (var lease = await maintenance.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Require((await running.WaitAsync(TimeSpan.FromSeconds(5))).Status == MacroRunStatus.Cancelled,
                "Core-only maintenance cancels session, not deadline");
            Require(host.CleanupCalls == 1 && registry.ActivitySnapshot().ActiveSessions == 0,
                "Core-only callback drained before lease");
            var revision = lease.Snapshot().Revision;
            var changes = new ProviderCatalogChanges(
                Array.Empty<IEnumerable<CommandDescriptor>>(),
                Array.Empty<IEnumerable<CommandDescriptor>>(),
                new[] { "external.plugin" },
                new Dictionary<string, string> { ["external.plugin"] = "1" });
            Require(lease.TryPlanChanges(revision, changes, out var plan) && plan != null,
                "Core-only public lease supports provider transition previews");
            Require(lease.Snapshot().Revision == revision, "preview is side-effect free");
            Require(lease.TryCommitPlan(plan!), "Core-only planned provider removal is atomic");
            Require(!lease.TryCommitPlan(plan!), "Core-only stale plan cannot replay");
        }
        var old = await new MacroRuntime().RunAsync(compilation.Program!, registry, new ConsumerCleanupHost());
        Require(old.Status == MacroRunStatus.CatalogMismatch, "Core-only old callback cannot survive unload");
        await VerifyUnsafeCleanupAdmissionAsync();
    }

    private static async Task VerifyUnsafeCleanupAdmissionAsync()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("external.cleanup", "1", "pulse", "external_pulse",
            CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
        var compilation = new MacroCompiler().Compile("external_pulse\n", registry);
        Require(compilation.Success && compilation.Program != null, "Core-only recovery compilation");
        var failing = new ConsumerFailingCleanupHost();
        var first = await new MacroRuntime().RunAsync(compilation.Program!, registry, failing);
        Require(first.ErrorCode == "MM2-E-CLEANUP" && registry.ActivitySnapshot().UnsafeCleanup,
            "Core-only failed cleanup quarantines catalog");
        var healthy = new ConsumerFailingCleanupHost { FailCleanup = false };
        var blocked = await new MacroRuntime().RunAsync(compilation.Program!, registry, healthy);
        Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY" && healthy.CleanupCalls == 0,
            "Core-only denied run never reaches host cleanup");
        registry.AcknowledgeCleanupRecovery();
        var restored = await new MacroRuntime().RunAsync(compilation.Program!, registry, healthy);
        Require(restored.Status == MacroRunStatus.Completed && healthy.CleanupCalls == 1,
            "Core-only recovery reopens execution");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ConsumerFailingCleanupHost : IExecutionHost, IExecutionCleanup
    {
        internal bool FailCleanup = true;
        internal int CleanupCalls;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            if (FailCleanup) throw new InvalidOperationException("private cleanup detail");
            return Task.CompletedTask;
        }
    }

    private sealed class ConsumerCleanupHost : IExecutionHost, IExecutionCleanup
    {
        private readonly TaskCompletionSource<bool>? _entered;
        private readonly TaskCompletionSource<bool>? _release;
        internal ConsumerCleanupHost(TaskCompletionSource<bool>? entered = null,
            TaskCompletionSource<bool>? release = null)
        {
            _entered = entered;
            _release = release;
        }
        internal int CleanupCalls;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public async Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            _entered?.TrySetResult(true);
            if (_release != null) await _release.Task;
        }
    }
}
