using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;

/// <summary>Direct-host, mock-only regression tests for uncertain mouse button
/// recovery. No native keyboard or pointer operations are emitted.</summary>
internal static class MacroExtMouseRecoveryIsolationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 incomplete mouse click quarantines every subsequent input kind", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
            };
            await PartialClickAsync(host);
            Need(host.HasPotentiallyHeldInput && host.TryAcquireSession() == null,
                "unsafe click must hold admission quarantine");
            int before = trace.Count;
            await AssertInputQuarantinedAsync(host);
            Need(trace.Count == before, "no callbacks may run while mouse release is uncertain");
            // Read-only queries are not physical input. Recovery quarantine does
            // not invent side effects or block pure observation unnecessarily.
            Need(await host.PixelAsync(20, 30, CancellationToken.None) == "#112233",
                "read-only pixel observation may continue");
            await host.CleanupAsync(CancellationToken.None);
            Need(!host.HasPotentiallyHeldInput, "successful release clears recovery journal");
            await host.MoveAsync(20, 30, CancellationToken.None);
            await host.ScrollAsync(120, CancellationToken.None);
            await host.KeyAsync("F1", CancellationToken.None);
            await host.TypeAsync("ok", CancellationToken.None);
            Need(trace.TakeLast(5).SequenceEqual(new[] { "mouse:up", "move:20,30",
                "wheel:120", "key:press", "type:ok" }),
                "all input kinds resume only after successful compensation");
        });

        await check("HOST-03 failed mouse recovery keeps all direct inputs quarantined until retry", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int releases = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
                if (action == "up" && ++releases == 1)
                    throw new InvalidOperationException("release failed");
            };
            await PartialClickAsync(host);
            await ExpectCleanupFaultAsync(host);
            int before = trace.Count;
            await AssertInputQuarantinedAsync(host);
            Need(trace.Count == before && host.HasPotentiallyHeldInput,
                "failed compensation cannot silently permit new physical input");
            await host.CleanupAsync(CancellationToken.None);
            Need(releases == 2 && !host.HasPotentiallyHeldInput,
                "one successful retry clears pending click exactly once");
            await host.CleanupAsync(CancellationToken.None);
            Need(releases == 2, "idempotent cleanup must not issue redundant mouse-up");
            using var admitted = host.TryAcquireSession();
            Need(admitted != null, "normal host admission resumes after verified recovery");
        });

        await check("HOST-03 cancelled cleanup token does not prevent emergency release", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
            };
            await PartialClickAsync(host);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await host.CleanupAsync(cancelled.Token);
            Need(!host.HasPotentiallyHeldInput && trace.Last() == "mouse:up",
                "emergency cleanup ignores cancelled execution token and sends release");
        });

        await check("HOST-03 successful click never blocks subsequent unrelated input", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            await host.MouseClickAsync(10, 20, CancellationToken.None);
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            await host.KeyUpAsync("Ctrl", CancellationToken.None);
            await host.MoveAsync(30, 40, CancellationToken.None);
            Need(trace.SequenceEqual(new[] { "move:10,20", "mouse:click", "key:down",
                "key:up", "move:30,40" }) && !host.HasPotentiallyHeldInput,
                "successful input path must remain compatible and need no mouse release");
        });
    }

    private static MacroExtEventHost Connected(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnMouseMove += (x, y) => trace.Add($"move:{x},{y}");
        host.OnSendMouseKey += (_, action) => trace.Add("mouse:" + action);
        host.OnSendKeyboardKey += (_, action) => trace.Add("key:" + action);
        host.OnMouseWheel += (delta, _) => trace.Add("wheel:" + delta);
        host.OnTypeText += text => trace.Add("type:" + text);
        host.OnGetPixel += (_, _) => "#112233";
        return host;
    }

    private static async Task PartialClickAsync(MacroExtEventHost host)
    {
        try { await host.MouseClickAsync(10, 20, CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message == "partial click") { return; }
        throw new InvalidOperationException("test failed to establish uncertain click state");
    }

    private static async Task ExpectCleanupFaultAsync(MacroExtEventHost host)
    {
        try { await host.CleanupAsync(CancellationToken.None); }
        catch (InvalidOperationException ex) when (ex.Message == "Physical input cleanup failed")
        { return; }
        throw new InvalidOperationException("first recovery attempt was not rejected");
    }

    private static async Task AssertInputQuarantinedAsync(MacroExtEventHost host)
    {
        foreach (Func<Task> operation in new Func<Task>[]
        {
            () => host.KeyAsync("F1", CancellationToken.None),
            () => host.KeyDownAsync("Ctrl", CancellationToken.None),
            () => host.KeyUpAsync("Ctrl", CancellationToken.None),
            () => host.TypeAsync("blocked", CancellationToken.None),
            () => host.MoveAsync(30, 40, CancellationToken.None),
            () => host.ScrollAsync(120, CancellationToken.None),
            () => host.MouseClickAsync(30, 40, CancellationToken.None)
        })
        {
            try { await operation(); }
            catch (InvalidOperationException ex) when (ex.Message == "Mouse click recovery required")
            { continue; }
            throw new InvalidOperationException("unsafe direct physical input escaped quarantine");
        }
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
