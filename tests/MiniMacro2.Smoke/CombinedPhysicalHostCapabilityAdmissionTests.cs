using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// Integration across the two concurrently developed protections: physical
/// FIFO admission/maintenance and fresh bounded capability snapshots in Core.
/// No Windows APIs or physical input are used.
/// </summary>
internal static class CombinedPhysicalHostCapabilityAdmissionTests
{
    private static void Require(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException(why);
    }

    private static async Task AwaitQueued(MacroExtEventHost host)
    {
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (host.AdmissionSnapshot.PendingWaiters != 1 && DateTime.UtcNow < deadline)
            await Task.Delay(5).ConfigureAwait(false);
        Require(host.AdmissionSnapshot.PendingWaiters == 1, "queued on exclusive physical host");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("Queued MacroExt callback respects capability removal before physical grant", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var compilation = new MacroCompiler().Compile("log pixel(1,2)\n", registry);
            Require(compilation.Success, "compile screen mock action");
            var host = new MacroExtEventHost(2);
            int pixels = 0;
            var trace = new List<string>();
            Func<int, int, string> handler = (x, y) => { pixels++; return "#ABCDEF"; };
            host.OnGetPixel += handler;
            host.OnTestOut += text => trace.Add("LOG:" + text);
            var occupied = host.TryAcquireSession();
            Require(occupied != null, "hold exclusive host before script admission");
            try
            {
                var queued = new MacroRuntime().RunWithOptionsAsync(compilation.Program!, registry,
                    host, new MacroExecutionOptions { WaitForHostCapacity = true });
                await AwaitQueued(host);
                host.OnGetPixel -= handler;
                occupied!.Dispose();
                var denied = await queued.WaitAsync(TimeSpan.FromSeconds(4));
                Require(denied.Status == MacroRunStatus.CapabilityMissing
                    && denied.ErrorCode == "MM2-E-CAPABILITY" && pixels == 0
                    && trace.Count == 0 && host.AdmissionSnapshot.PendingWaiters == 0,
                    "late revoked screen capability blocks callback and logging");
                host.OnGetPixel += handler;
                var recovered = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
                Require(recovered.Status == MacroRunStatus.Completed && pixels == 1
                    && trace.SequenceEqual(new[] { "LOG:#ABCDEF" }),
                    "physical gate and fresh capability view recover for next session");
            }
            finally { occupied!.Dispose(); }
        });

        await check("Queued MacroExt ambiguous query never starts physical callback", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var compilation = new MacroCompiler().Compile("log pixel(1,2)\n", registry);
            Require(compilation.Success, "compile ambiguity test");
            var host = new MacroExtEventHost(2);
            int queries = 0;
            Func<int, int, string> first = (x, y) => { queries++; return "#111111"; };
            Func<int, int, string> second = (x, y) => { queries++; return "#222222"; };
            host.OnGetPixel += first;
            var held = host.TryAcquireSession();
            Require(held != null, "physical slot reserved");
            try
            {
                var queued = new MacroRuntime().RunWithOptionsAsync(compilation.Program!, registry,
                    host, new MacroExecutionOptions { WaitForHostCapacity = true });
                await AwaitQueued(host);
                host.OnGetPixel += second;
                held!.Dispose();
                var denied = await queued.WaitAsync(TimeSpan.FromSeconds(4));
                Require(denied.Status == MacroRunStatus.CapabilityMissing
                    && denied.ErrorCode == "MM2-E-CAPABILITY" && queries == 0,
                    "two subscribers must not race execution after late host grant");
                host.OnGetPixel -= second;
                var again = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
                // No log subscription: pixel query itself must complete, while
                // subsequent logging fails safely without changing the query.
                Require(again.Status == MacroRunStatus.Faulted && again.ErrorCode == "MM2-E-HOST-LOG"
                    && queries == 1, "single query is allowed and missing log remains explicit");
            }
            finally { held!.Dispose(); }
        });
    }
}
