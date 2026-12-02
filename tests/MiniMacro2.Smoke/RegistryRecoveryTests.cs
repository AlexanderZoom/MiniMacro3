using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Quarantine is an admission boundary, not merely an unload guard.</summary>
internal static class RegistryRecoveryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Failed cleanup denies new execution before any host access", async () =>
        {
            var registry = Registry();
            var program = Compile(registry);
            var broken = new RecoveryHost { FailCleanup = true };
            var first = await new MacroRuntime().RunAsync(program, registry, broken);
            Require(first.Status == MacroRunStatus.Faulted && first.ErrorCode == "MM2-E-CLEANUP",
                "cleanup fault is not success");
            Require(broken.LogCalls == 1 && broken.CleanupCalls == 1, "initial effects were observed");
            var quarantined = registry.ActivitySnapshot();
            Require(quarantined.UnsafeCleanup && quarantined.ActiveSessions == 0,
                "unsafe cleanup latch remains after session drains");
            var probe = new RecoveryHost();
            var denied = await new MacroRuntime().RunAsync(program, registry, probe);
            Require(denied.Status == MacroRunStatus.Faulted && denied.ErrorCode == "MM2-E-HOST-RECOVERY",
                "dedicated recovery diagnostic");
            Require(probe.LeaseCalls == 0 && probe.LogCalls == 0 && probe.CleanupCalls == 0,
                "no new host lease, capability query, effects or cleanup while quarantined");
            Require(registry.ActivitySnapshot().ActiveSessions == 0, "denied run has no session");
        });

        await check("Quarantine protects direct Acquire and provider mutation", async () =>
        {
            var registry = Registry();
            var program = Compile(registry);
            await new MacroRuntime().RunAsync(program, registry, new RecoveryHost { FailCleanup = true });
            Require(registry.ActivitySnapshot().UnsafeCleanup, "cleanup must fail");
            try
            {
                using var ignored = registry.Acquire(program.Catalog);
                throw new InvalidOperationException("direct session admitted while unsafe");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("recovery required")) { }
            try
            {
                registry.RemoveProvider("recovery.plugin");
                throw new InvalidOperationException("provider unloaded while unsafe");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            try
            {
                using var ignored = await registry.BeginMaintenanceAsync();
                throw new InvalidOperationException("maintenance granted while unsafe");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("cleanup was unsafe")) { }
            Require(registry.Snapshot().Commands.Count == 1 &&
                !registry.ActivitySnapshot().MaintenanceActive, "catalog remains unchanged");
        });

        await check("Physical recovery acknowledgment reopens existing compiled program", async () =>
        {
            var registry = Registry();
            var program = Compile(registry);
            var original = registry.Snapshot().Revision;
            await new MacroRuntime().RunAsync(program, registry, new RecoveryHost { FailCleanup = true });
            var blocked = await new MacroRuntime().RunAsync(program, registry, new RecoveryHost());
            Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY", "must be quarantined");
            registry.AcknowledgeCleanupRecovery();
            Require(!registry.ActivitySnapshot().UnsafeCleanup &&
                registry.Snapshot().Revision.Equals(original), "recovery must not mutate provider catalog");
            var restoredHost = new RecoveryHost();
            var restored = await new MacroRuntime().RunAsync(program, registry, restoredHost);
            Require(restored.Status == MacroRunStatus.Completed && restoredHost.LogCalls == 1 &&
                restoredHost.CleanupCalls == 1, "old program runs only after explicit recovery");
        });

        await check("Catalog preview from before unsafe host cleanup cannot publish after recovery", async () =>
        {
            var registry = Registry();
            var before = registry.Snapshot();
            var remove = new ProviderCatalogChanges(Array.Empty<CommandDescriptor[]>(),
                Array.Empty<CommandDescriptor[]>(), new[] { "recovery.plugin" });
            Require(registry.TryPlanChanges(before.Revision, remove, out var oldPlan) && oldPlan != null,
                "plan prepared before host cleanup failure");
            var failed = await new MacroRuntime().RunAsync(Compile(registry), registry,
                new RecoveryHost { FailCleanup = true });
            Require(failed.ErrorCode == "MM2-E-CLEANUP" && registry.ActivitySnapshot().UnsafeCleanup,
                "host failure quarantines callbacks");
            registry.AcknowledgeCleanupRecovery();
            Require(registry.Snapshot().Revision == before.Revision,
                "recovery does not change public catalog revision");
            Require(!registry.TryCommitPlan(oldPlan!),
                "plan built before uncertain physical cleanup is stale after recovery");
            Require(registry.Snapshot().Commands.Count == 1, "old preview did not unload callbacks");
            Require(registry.TryPlanChanges(before.Revision, remove, out var fresh) && fresh != null,
                "fresh preview after verified recovery");
            Require(registry.TryCommitPlan(fresh!), "fresh plan can unload safely");
        });

        await check("Failed host lease release also quarantines new admission", async () =>
        {
            var registry = Registry();
            var program = Compile(registry);
            var broken = new RecoveryHost { FailLeaseRelease = true };
            var first = await new MacroRuntime().RunAsync(program, registry, broken);
            Require(first.Status == MacroRunStatus.Faulted && first.ErrorCode == "MM2-E-HOST-LEASE",
                "lease release fault");
            Require(registry.ActivitySnapshot().UnsafeCleanup, "lease fault must quarantine registry");
            var probe = new RecoveryHost();
            var blocked = await new MacroRuntime().RunAsync(program, registry, probe);
            Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY" && probe.LeaseCalls == 0 &&
                probe.LogCalls == 0, "no effects after failed lease release");
            registry.AcknowledgeCleanupRecovery();
            Require((await new MacroRuntime().RunAsync(program, registry, probe)).Status == MacroRunStatus.Completed,
                "recovery admits new host session");
        });

        await check("Pre-cancelled caller cannot bypass quarantine or touch host", async () =>
        {
            var registry = Registry();
            var program = Compile(registry);
            await new MacroRuntime().RunAsync(program, registry, new RecoveryHost { FailCleanup = true });
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var host = new RecoveryHost();
            var result = await new MacroRuntime().RunAsync(program, registry, host,
                cancellationToken: cancelled.Token);
            Require(result.Status == MacroRunStatus.Cancelled && result.ErrorCode == "MM2-E-CANCELLED",
                "caller cancellation wins before session admission");
            Require(host.LeaseCalls == 0 && host.LogCalls == 0 && host.CleanupCalls == 0 &&
                registry.ActivitySnapshot().UnsafeCleanup, "cancel cannot clear recovery latch");
        });

        await check("Quarantine and catalog mismatch remain distinct failure modes", async () =>
        {
            var registry = Registry();
            var stale = Compile(registry);
            registry.Register(new CommandDescriptor("recovery.plugin", "1", "extra", "extra",
                CommandKind.Action, 0, 0, "", (args, token) => Task.FromResult(MacroValue.Unit)));
            var current = Compile(registry);
            await new MacroRuntime().RunAsync(current, registry, new RecoveryHost { FailCleanup = true });
            var blocked = await new MacroRuntime().RunAsync(stale, registry, new RecoveryHost());
            Require(blocked.ErrorCode == "MM2-E-HOST-RECOVERY", "unsafe physical host takes precedence");
            registry.AcknowledgeCleanupRecovery();
            var mismatch = await new MacroRuntime().RunAsync(stale, registry, new RecoveryHost());
            Require(mismatch.Status == MacroRunStatus.CatalogMismatch && mismatch.ErrorCode == "MM2-E-CATALOG",
                "catalog revision remains independently enforced after recovery");
        });

        await check("Quarantine is isolated per registry", async () =>
        {
            var damaged = Registry();
            var healthy = Registry();
            await new MacroRuntime().RunAsync(Compile(damaged), damaged,
                new RecoveryHost { FailCleanup = true });
            Require(damaged.ActivitySnapshot().UnsafeCleanup &&
                !healthy.ActivitySnapshot().UnsafeCleanup, "separate host boundaries");
            var host = new RecoveryHost();
            var run = await new MacroRuntime().RunAsync(Compile(healthy), healthy, host);
            Require(run.Status == MacroRunStatus.Completed && host.LogCalls == 1,
                "unrelated registry remains available");
        });
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandDescriptor("recovery.plugin", "1", "pulse", "pulse",
            CommandKind.Action, 0, 0, "", (args, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(MacroValue.Unit);
            }));
        return registry;
    }

    private static CompiledProgram Compile(CommandRegistry registry)
    {
        var result = new MacroCompiler().Compile("pulse\nlog 'effect'\n", registry);
        Require(result.Success && result.Program != null, "compile");
        return result.Program!;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class RecoveryHost : IExecutionHost, IExecutionCleanup, IExecutionSessionLease
    {
        internal int LeaseCalls;
        internal int LogCalls;
        internal int CleanupCalls;
        internal bool FailCleanup;
        internal bool FailLeaseRelease;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public IDisposable? TryAcquireSession()
        {
            LeaseCalls++;
            return new HostLease(FailLeaseRelease);
        }
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            LogCalls++;
            return Task.CompletedTask;
        }
        public Task CleanupAsync(CancellationToken token)
        {
            CleanupCalls++;
            if (FailCleanup) throw new InvalidOperationException("private cleanup detail");
            return Task.CompletedTask;
        }
        private sealed class HostLease : IDisposable
        {
            private readonly bool _fail;
            internal HostLease(bool fail) { _fail = fail; }
            public void Dispose()
            {
                if (_fail) throw new InvalidOperationException("private lease detail");
            }
        }
    }
}
