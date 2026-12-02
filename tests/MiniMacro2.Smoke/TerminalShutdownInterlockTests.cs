using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// The provider-unload boundary must not complete while either an exclusive
/// catalog update or a physical host maintenance lease is still owned.
/// All checks are headless and perform no actual OS input.
/// </summary>
internal static class TerminalShutdownInterlockTests
{
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static async Task ExpectCancelled(Task pending)
    {
        try
        {
            await pending.WaitAsync(TimeSpan.FromSeconds(4));
            throw new InvalidOperationException("Cancelled shutdown observer completed normally");
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Both provider maintenance leases delay coordinated terminal unload", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var catalog = await registry.BeginMaintenanceAsync();
            var physical = await host.BeginAdmissionMaintenanceAsync();
            var shutdown = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            Require(!shutdown.IsCompleted && registry.ActivitySnapshot().IsShutdown &&
                host.AdmissionSnapshot.IsShutdown, "both admission gates must close immediately");
            physical.Dispose();
            Require(!shutdown.IsCompleted, "catalog lease still guards callback lifetime");
            catalog.Dispose();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance && host.TryAcquireSession() == null,
                "releasing maintenance must finish drain without reopening admission");
        });

        await check("Catalog release alone cannot certify a physical provider unload", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var catalog = await registry.BeginMaintenanceAsync();
            var physical = await host.BeginAdmissionMaintenanceAsync();
            var shutdown = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            catalog.Dispose();
            Require(!shutdown.IsCompleted, "physical lease still guards callbacks");
            physical.Dispose();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown,
                "both components must remain permanently closed");
        });

        await check("Cancelled coordinated shutdown observer leaves both gates terminal", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var catalog = await registry.BeginMaintenanceAsync();
            var physical = await host.BeginAdmissionMaintenanceAsync();
            using var cancel = new CancellationTokenSource();
            var shutdown = MacroExtProviderShutdown.ShutdownAsync(registry, host, cancel.Token);
            cancel.Cancel();
            await ExpectCancelled(shutdown);
            Require(registry.ActivitySnapshot().IsShutdown && host.AdmissionSnapshot.IsShutdown &&
                registry.ActivitySnapshot().MaintenanceActive &&
                host.AdmissionSnapshot.IsInMaintenance,
                "observer cancellation cannot release or reopen provider maintenance");
            physical.Dispose();
            catalog.Dispose();
            await MacroExtProviderShutdown.ShutdownAsync(registry, host)
                .WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Shutdown rejects catalog mutation but permits diagnostic snapshot during drain", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var update = await MacroExtProviderUpdate.BeginAsync(registry, host);
            var snapshot = update.Snapshot();
            var shutdown = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            Require(!shutdown.IsCompleted, "update must block terminal drain");
            Require(update.Snapshot().Revision == snapshot.Revision,
                "immutable metadata is still observable during shutdown");
            try
            {
                update.TryApplyChanges(snapshot.Revision, new ProviderCatalogChanges(
                    Array.Empty<IEnumerable<CommandDescriptor>>(),
                    Array.Empty<IEnumerable<CommandDescriptor>>(), Array.Empty<string>()));
                throw new InvalidOperationException("terminal provider write was accepted");
            }
            catch (RegistryShutdownException) { }
            update.Dispose();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(registry.Snapshot().Revision == snapshot.Revision,
                "denied transaction did not change installed callbacks");
        });

        await check("Shutdown supersedes pending provider maintenance without a stale lease", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            using var active = registry.Acquire(registry.Snapshot());
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            Require(!pending.IsCompleted && registry.ActivitySnapshot().MaintenanceActive,
                "pending update must have closed registry admission");
            var shutdown = MacroExtProviderShutdown.ShutdownAsync(registry, host);
            active.Dispose();
            try
            {
                using var stale = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new InvalidOperationException("stale update acquired after shutdown");
            }
            catch (RegistryShutdownException) { }
            await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance, "failed acquisition released both gates");
        });

        await check("Registry terminal close during physical maintenance wait refuses stale update", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var activePhysical = host.TryAcquireSession();
            Require(activePhysical != null, "reserve physical slot before provider update");
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host);
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (!host.AdmissionSnapshot.IsInMaintenance && DateTime.UtcNow < deadline)
                await Task.Delay(5);
            Require(!pending.IsCompleted && host.AdmissionSnapshot.IsInMaintenance &&
                registry.ActivitySnapshot().MaintenanceActive,
                "physical drain must delay complete provider update");
            var terminal = registry.ShutdownAsync();
            activePhysical!.Dispose();
            try
            {
                using var stale = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                throw new InvalidOperationException("terminal registry granted a provider update");
            }
            catch (RegistryShutdownException) { }
            await terminal.WaitAsync(TimeSpan.FromSeconds(4));
            Require(!host.AdmissionSnapshot.IsInMaintenance &&
                !registry.ActivitySnapshot().MaintenanceActive,
                "stale update released both exclusive leases");
            await host.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(4));
        });

        await check("Cancelling update during host admission drain releases both gates", async () =>
        {
            var registry = new CommandRegistry();
            var host = new MacroExtEventHost();
            var activePhysical = host.TryAcquireSession();
            Require(activePhysical != null, "reserve physical callback slot");
            using var cancel = new CancellationTokenSource();
            var pending = MacroExtProviderUpdate.BeginAsync(registry, host, cancel.Token);
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (!host.AdmissionSnapshot.IsInMaintenance && DateTime.UtcNow < deadline)
                await Task.Delay(5);
            Require(host.AdmissionSnapshot.IsInMaintenance, "host gate must enter maintenance");
            cancel.Cancel();
            await ExpectCancelled(pending);
            activePhysical!.Dispose();
            Require(!registry.ActivitySnapshot().MaintenanceActive &&
                !host.AdmissionSnapshot.IsInMaintenance &&
                !registry.ActivitySnapshot().IsShutdown && !host.AdmissionSnapshot.IsShutdown,
                "cancelled nonterminal update must resume both gates");
            using var resumed = host.TryAcquireSession();
            Require(resumed != null, "physical admission resumed after safe cancellation");
        });

        await check("A terminal provider cannot execute a compiled core script", async () =>
        {
            var registry = new CommandRegistry();
            var compiled = new MacroCompiler().Compile("log 'should never run'\n", registry);
            Require(compiled.Success && compiled.Program != null, "compile before unload");
            var host = new MacroExtEventHost();
            int callbacks = 0;
            host.OnTestOut += _ => Interlocked.Increment(ref callbacks);
            await MacroExtProviderShutdown.ShutdownAsync(registry, host);
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Require(result.ErrorCode == "MM2-E-REGISTRY-SHUTDOWN" && callbacks == 0,
                "closed registry prevents host side effects and returns stable diagnostic");
        });

        await check("Independent provider pairs remain unaffected by terminal closure", async () =>
        {
            var firstRegistry = new CommandRegistry();
            var firstHost = new MacroExtEventHost();
            var secondRegistry = new CommandRegistry();
            var secondHost = new MacroExtEventHost();
            await MacroExtProviderShutdown.ShutdownAsync(firstRegistry, firstHost);
            var second = new MacroCompiler().Compile("log 'still running'\n", secondRegistry);
            Require(second.Success && second.Program != null, "compile independent macro");
            int callbacks = 0;
            secondHost.OnTestOut += _ => Interlocked.Increment(ref callbacks);
            var result = await new MacroRuntime().RunAsync(second.Program!, secondRegistry, secondHost);
            Require(result.Status == MacroRunStatus.Completed && callbacks == 1 &&
                !secondRegistry.ActivitySnapshot().IsShutdown && !secondHost.AdmissionSnapshot.IsShutdown,
                "shutdown scope must not leak into another registry and physical host");
            await MacroExtProviderShutdown.ShutdownAsync(secondRegistry, secondHost);
        });
    }
}
