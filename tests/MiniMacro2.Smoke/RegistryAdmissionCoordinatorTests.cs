using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// End-to-end regression contract for the extracted per-registry admission
/// scheduler. The tests use an in-memory host, never physical input.
/// </summary>
internal static class RegistryAdmissionCoordinatorTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static CompiledProgram Compile(CommandRegistry registry)
    {
        var compilation = new MacroCompiler().Compile("log \"admitted\"\n", registry);
        Require(compilation.Success, "compile admission scenario");
        return compilation.Program!;
    }

    private static async Task AwaitQueue(CommandRegistry registry, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (registry.ActivitySnapshot().PendingAdmissionWaiters != expected)
        {
            if (DateTime.UtcNow > deadline)
                throw new InvalidOperationException("queue did not reach " + expected);
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Extracted scheduler preserves immediate refusal and recovery", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var program = Compile(registry);
            var host = new RecordingHost();
            using (registry.Acquire(registry.Snapshot()))
            {
                var result = await new MacroRuntime().RunAsync(program, registry, host);
                Require(result.ErrorCode == "MM2-E-SESSION-LIMIT"
                    && registry.ActivitySnapshot().CapacityRefusals == 1
                    && registry.ActivitySnapshot().AdmissionWaitRefusals == 0
                    && host.Trace.Count == 0, "no early host operation or queue");
            }
            var admitted = await new MacroRuntime().RunAsync(program, registry, host);
            Require(admitted.Status == MacroRunStatus.Completed
                && host.Trace.SequenceEqual(new[] { "LOG:admitted" })
                && registry.ActivitySnapshot().ActiveSessions == 0,
                "released slot returns to normal admission");
        });

        await check("Extracted scheduler forwards cancelled FIFO head to successor", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var compiled = Compile(registry);
            var occupied = registry.Acquire(registry.Snapshot());
            using var cancel = new CancellationTokenSource();
            var firstHost = new RecordingHost();
            var secondHost = new RecordingHost();
            try
            {
                var first = new MacroRuntime().RunWithOptionsAsync(compiled, registry, firstHost,
                    new MacroExecutionOptions { WaitForCapacity = true }, cancel.Token);
                await AwaitQueue(registry, 1);
                var second = new MacroRuntime().RunWithOptionsAsync(compiled, registry, secondHost,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await AwaitQueue(registry, 2);
                cancel.Cancel();
                Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Cancelled,
                    "cancelled head");
                await AwaitQueue(registry, 1);
                occupied.Dispose();
                Require((await second.WaitAsync(TimeSpan.FromSeconds(4))).Status == MacroRunStatus.Completed
                    && secondHost.Trace.SequenceEqual(new[] { "LOG:admitted" })
                    && firstHost.Trace.Count == 0
                    && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "successor receives vacancy, cancelled caller has no effects");
            }
            finally { occupied.Dispose(); }
        });

        await check("Extracted scheduler isolates admission counters between registries", async () =>
        {
            var a = new CommandRegistry(1, 1);
            var b = new CommandRegistry(2, 2);
            var programA = Compile(a);
            var programB = Compile(b);
            using var one = a.Acquire(a.Snapshot());
            using var two = b.Acquire(b.Snapshot());
            Require((await new MacroRuntime().RunAsync(programA, a, new RecordingHost()))
                .ErrorCode == "MM2-E-SESSION-LIMIT", "first registry saturated");
            var admitted = await new MacroRuntime().RunAsync(programB, b, new RecordingHost());
            Require(admitted.Status == MacroRunStatus.Completed
                && a.ActivitySnapshot().CapacityRefusals == 1
                && b.ActivitySnapshot().CapacityRefusals == 0
                && b.ActivitySnapshot().ActiveSessions == 1,
                "second registry is neither saturated nor charged");
        });

        await check("Extracted scheduler maintenance rejects all queued callbacks", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var compiled = Compile(registry);
            var occupied = registry.Acquire(registry.Snapshot());
            var hostA = new RecordingHost();
            var hostB = new RecordingHost();
            try
            {
                var first = new MacroRuntime().RunWithOptionsAsync(compiled, registry, hostA,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await AwaitQueue(registry, 1);
                var second = new MacroRuntime().RunWithOptionsAsync(compiled, registry, hostB,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await AwaitQueue(registry, 2);
                var maintain = registry.BeginMaintenanceAsync();
                Require((await first.WaitAsync(TimeSpan.FromSeconds(4))).ErrorCode ==
                    "MM2-E-CATALOG-MAINTENANCE", "first waiter refused");
                Require((await second.WaitAsync(TimeSpan.FromSeconds(4))).ErrorCode ==
                    "MM2-E-CATALOG-MAINTENANCE", "second waiter refused");
                Require(hostA.Trace.Count == 0 && hostB.Trace.Count == 0
                    && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "maintenance did not invoke callback or leave waiters");
                occupied.Dispose();
                using (var lease = await maintain.WaitAsync(TimeSpan.FromSeconds(4)))
                    Require(registry.ActivitySnapshot().MaintenanceActive, "exclusive maintenance");
                Require((await new MacroRuntime().RunAsync(compiled, registry,
                    new RecordingHost())).Status == MacroRunStatus.Completed,
                    "reusable once maintenance ends");
            }
            finally { occupied.Dispose(); }
        });

        await check("Extracted scheduler shutdown wakes queue and stays terminal", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var compiled = Compile(registry);
            var occupied = registry.Acquire(registry.Snapshot());
            var host = new RecordingHost();
            try
            {
                var queued = new MacroRuntime().RunWithOptionsAsync(compiled, registry, host,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await AwaitQueue(registry, 1);
                var shutdown = registry.ShutdownAsync();
                Require((await queued.WaitAsync(TimeSpan.FromSeconds(4))).ErrorCode ==
                    "MM2-E-REGISTRY-SHUTDOWN", "terminal waiter rejected");
                Require(!shutdown.IsCompleted && host.Trace.Count == 0
                    && registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "shutdown waits for actual session while refusing effects");
                occupied.Dispose();
                await shutdown.WaitAsync(TimeSpan.FromSeconds(4));
                Require((await new MacroRuntime().RunAsync(compiled, registry, host)).ErrorCode ==
                    "MM2-E-REGISTRY-SHUTDOWN", "terminal state cannot reopen");
                Require(host.Trace.Count == 0, "terminal shutdown has no host effect");
            }
            finally { occupied.Dispose(); }
        });

        await check("Short aborted maintenance cannot spin or steal a FIFO slot", async () =>
        {
            var registry = new CommandRegistry(1, 2);
            var compiled = Compile(registry);
            var occupied = registry.Acquire(registry.Snapshot());
            var host = new RecordingHost();
            try
            {
                var pending = new MacroRuntime().RunWithOptionsAsync(compiled, registry, host,
                    new MacroExecutionOptions { WaitForCapacity = true });
                await AwaitQueue(registry, 1);
                using var abort = new CancellationTokenSource();
                var update = registry.BeginMaintenanceAsync(abort.Token);
                // Terminal maintenance wakes the waiter. Closing this *temporary*
                // window before its continuation runs must never leave it polling
                // a previously completed signal while capacity is still occupied.
                abort.Cancel();
                try
                {
                    await update.WaitAsync(TimeSpan.FromSeconds(4));
                    throw new InvalidOperationException("Aborted maintenance unexpectedly granted");
                }
                catch (OperationCanceledException) { }
                Require(!registry.ActivitySnapshot().MaintenanceActive
                    && registry.ActivitySnapshot().ActiveSessions == 1
                    && host.Trace.Count == 0, "aborted window kept real session alive");
                // Either the waiter observed the maintenance refusal, or the
                // interval closed before it resumed. Both outcomes are safe;
                // neither may run the host before a slot is available.
                if (pending.IsCompleted)
                {
                    var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                    Require(result.ErrorCode == "MM2-E-CATALOG-MAINTENANCE"
                        && host.Trace.Count == 0, "maintenance race refuses the waiter safely");
                }
                occupied.Dispose();
                if (!pending.IsCompleted)
                {
                    var result = await pending.WaitAsync(TimeSpan.FromSeconds(4));
                    Require(result.Status == MacroRunStatus.Completed
                        || result.ErrorCode == "MM2-E-CATALOG-MAINTENANCE",
                        "woken waiter either admitted after release or rejected by maintenance");
                }
                Require(registry.ActivitySnapshot().PendingAdmissionWaiters == 0,
                    "aborted maintenance eventually reclaims its queue node");
            }
            finally { occupied.Dispose(); }
        });

        await check("Extracted scheduler cancellation never spends bounded queue slots", async () =>
        {
            var registry = new CommandRegistry(1, 1);
            var compiled = Compile(registry);
            using var occupied = registry.Acquire(registry.Snapshot());
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunWithOptionsAsync(compiled, registry, host,
                new MacroExecutionOptions { WaitForCapacity = true }, cancel.Token);
            Require(result.Status == MacroRunStatus.Cancelled
                && registry.ActivitySnapshot().PendingAdmissionWaiters == 0
                && registry.ActivitySnapshot().AdmissionWaitRefusals == 0
                && registry.ActivitySnapshot().CapacityRefusals == 0
                && host.Trace.Count == 0, "pre-cancel is neither queued nor executed");
        });
    }
}
