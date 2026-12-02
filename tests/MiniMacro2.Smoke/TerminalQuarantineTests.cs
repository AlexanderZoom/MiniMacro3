using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// A drained registry is not an unload permit after host cleanup or lease faults.
/// All test hosts are synthetic; no OS input is ever generated.
/// </summary>
internal static class TerminalQuarantineTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static (CommandRegistry Registry, CompiledProgram Program) Setup()
    {
        var registry = new CommandRegistry();
        var compiled = new MacroCompiler().Compile("log 'one'\n", registry);
        Require(compiled.Success && compiled.Program != null, "compile core-only log");
        return (registry, compiled.Program!);
    }

    private static async Task Quarantine(CommandRegistry registry, CompiledProgram program,
        bool leaseFault = false)
    {
        var host = new BrokenHost { FailCleanup = !leaseFault, FailLeaseRelease = leaseFault };
        var result = await new MacroRuntime().RunAsync(program, registry, host);
        Require(result.Status == MacroRunStatus.Faulted &&
            result.ErrorCode == (leaseFault ? "MM2-E-HOST-LEASE" : "MM2-E-CLEANUP"),
            "expected failed physical cleanup/lease");
        Require(registry.ActivitySnapshot().UnsafeCleanup &&
            registry.ActivitySnapshot().ActiveSessions == 0, "quarantine must persist after drain");
    }

    private static async Task RequireRefused(Task stop)
    {
        try
        {
            await stop.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Unrecoverable provider was certified safe for unload");
        }
        catch (HostRecoveryRequiredException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Terminal shutdown rejects already-quarantined cleanup", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program);
            await RequireRefused(registry.ShutdownAsync());
            Require(registry.ActivitySnapshot().IsShutdown && registry.ActivitySnapshot().UnsafeCleanup,
                "shutdown must remain permanent and unsafe");
            var denied = await new MacroRuntime().RunAsync(program, registry, new BrokenHost());
            Require(denied.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN",
                "terminal state has precedence over quarantine for new runs");
        });

        await check("Terminal shutdown rejects failed physical lease release", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program, leaseFault: true);
            await RequireRefused(registry.ShutdownAsync());
            await RequireRefused(registry.ShutdownAsync());
            Require(registry.ActivitySnapshot().UnsafeCleanup, "failure must persist across retries");
        });

        await check("Cooperative terminal shutdown cannot mask previous unsafe cleanup", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program);
            await RequireRefused(registry.ShutdownAndCancelAsync());
            Require(registry.ActivitySnapshot().IsShutdown, "cancelling active work must not reopen");
        });

        await check("Terminal recovery requires that shutdown has begun", () =>
        {
            var (registry, _) = Setup();
            try
            {
                registry.AcknowledgeTerminalCleanupRecovery();
                throw new InvalidOperationException("early terminal acknowledgement accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("must begin")) { }
            Require(!registry.ActivitySnapshot().IsShutdown, "precondition must not mutate state");
            return Task.CompletedTask;
        });

        await check("Normal recovery API cannot reopen terminal registry", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program);
            await RequireRefused(registry.ShutdownAsync());
            try
            {
                registry.AcknowledgeCleanupRecovery();
                throw new InvalidOperationException("ordinary acknowledge reopened terminal registry");
            }
            catch (RegistryShutdownException) { }
            Require(registry.ActivitySnapshot().UnsafeCleanup, "unsafe latch untouched");
        });

        await check("Terminal recovery never reopens execution or catalog mutation", async () =>
        {
            var (registry, program) = Setup();
            var revision = registry.Snapshot().Revision;
            await Quarantine(registry, program);
            await RequireRefused(registry.ShutdownAsync());
            registry.AcknowledgeTerminalCleanupRecovery();
            await registry.ShutdownAsync();
            Require(registry.ActivitySnapshot().IsShutdown && !registry.ActivitySnapshot().UnsafeCleanup &&
                registry.Snapshot().Revision == revision, "terminal recovery must not modify the catalog");
            var denied = await new MacroRuntime().RunAsync(program, registry, new BrokenHost());
            Require(denied.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN", "terminal state remains final");
            try
            {
                registry.RemoveProvider("missing");
                throw new InvalidOperationException("terminal mutation accepted");
            }
            catch (RegistryShutdownException) { }
        });

        await check("Repeated terminal acknowledgement never silently certifies a second cleanup", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program);
            await RequireRefused(registry.ShutdownAsync());
            registry.AcknowledgeTerminalCleanupRecovery();
            try
            {
                registry.AcknowledgeTerminalCleanupRecovery();
                throw new InvalidOperationException("spurious acknowledgement accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("No pending unsafe cleanup")) { }
            await registry.ShutdownAsync();
        });

        await check("Terminal recovery cannot bypass a live registry session", async () =>
        {
            var (registry, program) = Setup();
            using var active = registry.Acquire(program.Catalog);
            var terminal = registry.ShutdownAsync();
            Require(!terminal.IsCompleted, "live lease blocks terminal drain");
            try
            {
                registry.AcknowledgeTerminalCleanupRecovery();
                throw new InvalidOperationException("live session recovery accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("leases or maintenance")) { }
            active.Dispose();
            await terminal.WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Terminal recovery cannot bypass active catalog maintenance", async () =>
        {
            var (registry, _) = Setup();
            using var maintenance = await registry.BeginMaintenanceAsync();
            var closing = registry.ShutdownAsync();
            Require(!closing.IsCompleted, "terminal drain must wait for maintenance disposal");
            try
            {
                registry.AcknowledgeTerminalCleanupRecovery();
                throw new InvalidOperationException("maintenance bypass accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("leases or maintenance")) { }
            maintenance.Dispose();
            await closing.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().IsShutdown &&
                !registry.ActivitySnapshot().MaintenanceActive,
                "maintenance disposal never reopens terminal");
        });

        await check("Failed cleanup after shutdown began cannot be certified safe", async () =>
        {
            var (registry, program) = Setup();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new BrokenHost { FailCleanup = true, CleanupEntered = entered, CleanupRelease = release };
            var macro = new MacroRuntime().RunAsync(program, registry, host);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var stop = registry.ShutdownAsync();
            Require(!stop.IsCompleted && registry.ActivitySnapshot().ActiveSessions == 1,
                "callback is still part of terminal drain");
            release.TrySetResult(true);
            var result = await macro.WaitAsync(TimeSpan.FromSeconds(4));
            Require(result.ErrorCode == "MM2-E-CLEANUP", "blocked cleanup fault must surface");
            await RequireRefused(stop);
            Require(registry.ActivitySnapshot().UnsafeCleanup, "terminal shutdown sees late failure");
        });

        await check("Cancelled shutdown wait does not erase unsafe cleanup", async () =>
        {
            var registry = new CommandRegistry(2);
            var compiled = new MacroCompiler().Compile("log 'one'\n", registry);
            Require(compiled.Success && compiled.Program != null, "compile parallel-session scenario");
            var program = compiled.Program!;
            using var held = registry.Acquire(program.Catalog);
            var failed = await new MacroRuntime().RunAsync(program, registry,
                new BrokenHost { FailCleanup = true });
            Require(failed.ErrorCode == "MM2-E-CLEANUP" &&
                registry.ActivitySnapshot().ActiveSessions == 1 &&
                registry.ActivitySnapshot().UnsafeCleanup, "quarantine persists with an older lease");
            using var cancel = new CancellationTokenSource();
            var interrupted = registry.ShutdownAsync(cancel.Token);
            Require(!interrupted.IsCompleted, "the shutdown waiter sees a live lease");
            cancel.Cancel();
            try
            {
                await interrupted;
                throw new InvalidOperationException("cancelled terminal wait accepted");
            }
            catch (OperationCanceledException) { }
            Require(registry.ActivitySnapshot().IsShutdown && registry.ActivitySnapshot().UnsafeCleanup,
                "terminal shutdown and quarantine persist");
            held.Dispose();
            await RequireRefused(registry.ShutdownAsync());
        });

        await check("Coordinated physical-provider unload rejects quarantined registry", async () =>
        {
            var (registry, program) = Setup();
            await Quarantine(registry, program);
            var physical = new MacroExtEventHost();
            await RequireRefused(MacroExtProviderShutdown.ShutdownAsync(registry, physical));
            Require(physical.AdmissionSnapshot.IsShutdown && registry.ActivitySnapshot().IsShutdown,
                "both gates are permanently closed");
            registry.AcknowledgeTerminalCleanupRecovery();
            await MacroExtProviderShutdown.ShutdownAsync(registry, physical);
            Require(physical.TryAcquireSession() == null && !registry.ActivitySnapshot().UnsafeCleanup,
                "physical host remains closed after verified registry recovery");
        });

        await check("Independent registry is not poisoned by a different shutdown fault", async () =>
        {
            var (bad, program) = Setup();
            var (good, valid) = Setup();
            await Quarantine(bad, program);
            await RequireRefused(bad.ShutdownAsync());
            var safe = await new MacroRuntime().RunAsync(valid, good, new BrokenHost());
            Require(safe.Status == MacroRunStatus.Completed && !good.ActivitySnapshot().UnsafeCleanup,
                "unrelated owner unaffected");
        });
    }

    private sealed class BrokenHost : IExecutionHost, IExecutionCleanup, IExecutionSessionLease
    {
        internal bool FailCleanup;
        internal bool FailLeaseRelease;
        internal TaskCompletionSource<bool>? CleanupEntered;
        internal TaskCompletionSource<bool>? CleanupRelease;
        public IReadOnlyCollection<string> Capabilities => Array.Empty<string>();
        public IDisposable? TryAcquireSession() => new HostLease(FailLeaseRelease);
        public Task WaitAsync(TimeSpan duration, CancellationToken token) => Task.CompletedTask;
        public Task LogAsync(string message, CancellationToken token) => Task.CompletedTask;
        public async Task CleanupAsync(CancellationToken token)
        {
            CleanupEntered?.TrySetResult(true);
            if (CleanupRelease != null) await CleanupRelease.Task.ConfigureAwait(false);
            if (FailCleanup) throw new InvalidOperationException("sensitive host cleanup details");
        }

        private sealed class HostLease : IDisposable
        {
            private readonly bool _fail;
            internal HostLease(bool fail) { _fail = fail; }
            public void Dispose()
            {
                if (_fail) throw new InvalidOperationException("sensitive host lease details");
            }
        }
    }
}
