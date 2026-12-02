using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;

/// <summary>
/// Pure mock regression for a keyboard callback that may partially inject a
/// key chord before faulting or observing cancellation. No OS input is sent.
/// </summary>
internal static class MacroExtKeyboardRecoveryIsolationTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 partial keyboard press quarantines all direct physical input", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            bool failFirstPress = true;
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "press" && failFirstPress)
                {
                    failFirstPress = false;
                    throw new InvalidOperationException("partial press");
                }
            };
            await FaultAsync(() => host.KeyAsync("Ctrl+S", CancellationToken.None), "partial press");
            Need(host.HasPotentiallyHeldInput && host.TryAcquireSession() == null,
                "uncertain keys must remain held for cleanup and block new sessions");
            int before = trace.Count;
            await AssertInputQuarantinedAsync(host);
            Need(trace.Count == before, "quarantine prevents physical callbacks");
            Need(await host.PixelAsync(20, 30, CancellationToken.None) == "#123456",
                "read-only pixel inspection remains safe");
            await host.CleanupAsync(CancellationToken.None);
            Need(!host.HasPotentiallyHeldInput && trace.TakeLast(2).SequenceEqual(new[]
                { "key:S:up", "key:Ctrl:up" }), "emergency chord release is in reverse order");
            await host.MoveAsync(40, 50, CancellationToken.None);
            await host.KeyAsync("A", CancellationToken.None);
            Need(trace.TakeLast(2).SequenceEqual(new[] { "move:40,50", "key:A:press" }),
                "host resumes all input after verified recovery");
        });

        await check("HOST-03 failed down callback requires cleanup before further input", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "down") throw new InvalidOperationException("partial down");
            };
            await FaultAsync(() => host.KeyDownAsync("Ctrl", CancellationToken.None), "partial down");
            await AssertInputQuarantinedAsync(host);
            await host.CleanupAsync(CancellationToken.None);
            Need(trace.SequenceEqual(new[] { "key:Ctrl:down", "key:Ctrl:up" }),
                "faulted keydown is released exactly once");
        });

        await check("HOST-03 failed keyup remains quarantined until cleanup retry succeeds", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            int ups = 0;
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "up" && ++ups < 3)
                    throw new InvalidOperationException("partial up");
            };
            await host.KeyDownAsync("Alt", CancellationToken.None);
            await host.MoveAsync(10, 20, CancellationToken.None); // ordinary held keys are permitted
            await FaultAsync(() => host.KeyUpAsync("Alt", CancellationToken.None), "partial up");
            await AssertInputQuarantinedAsync(host);
            await FaultAsync(() => host.CleanupAsync(CancellationToken.None),
                "Physical input cleanup failed");
            await AssertInputQuarantinedAsync(host);
            await host.CleanupAsync(CancellationToken.None);
            Need(ups == 3 && !host.HasPotentiallyHeldInput,
                "failed release is retried and eventually acknowledged");
            await host.CleanupAsync(CancellationToken.None);
            Need(ups == 3, "idempotent cleanup does not duplicate completed release");
            await host.ScrollAsync(120, CancellationToken.None);
            Need(trace.Last() == "wheel:120", "scroll resumes after successful recovery");
        });

        await check("HOST-03 cancelled keyboard press quarantines input but not compensation", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            using var source = new CancellationTokenSource();
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "press") source.Cancel();
            };
            await CancelledAsync(() => host.KeyAsync("Ctrl+S", source.Token));
            await AssertInputQuarantinedAsync(host);
            await host.CleanupAsync(source.Token);
            Need(!host.HasPotentiallyHeldInput && trace.TakeLast(2).SequenceEqual(new[]
                { "key:S:up", "key:Ctrl:up" }),
                "cancelled execution cannot suppress emergency release");
        });

        await check("HOST-03 normal keydown/keyup and rejected unowned keyup do not quarantine", async () =>
        {
            var trace = new List<string>();
            var host = Connected(trace);
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            await FaultAsync(() => host.KeyUpAsync("Shift", CancellationToken.None),
                "Key was not held by this host session");
            await host.TypeAsync("hello", CancellationToken.None);
            await host.KeyUpAsync("Ctrl", CancellationToken.None);
            await host.MouseClickAsync(5, 8, CancellationToken.None);
            Need(!host.HasPotentiallyHeldInput && trace.SequenceEqual(new[]
                { "key:Ctrl:down", "text:hello", "key:Ctrl:up", "move:5,8", "mouse:click" }),
                "successful deliberate chord and harmless validation fault stay compatible");
        });
    }

    private static MacroExtEventHost Connected(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnSendKeyboardKey += (keys, action) => trace.Add("key:" +
            string.Join("+", keys) + ":" + action);
        host.OnSendMouseKey += (_, action) => trace.Add("mouse:" + action);
        host.OnMouseMove += (x, y) => trace.Add($"move:{x},{y}");
        host.OnMouseWheel += (delta, _) => trace.Add("wheel:" + delta);
        host.OnTypeText += text => trace.Add("text:" + text);
        host.OnGetPixel += (_, _) => "#123456";
        return host;
    }

    private static async Task AssertInputQuarantinedAsync(MacroExtEventHost host)
    {
        foreach (Func<Task> operation in new Func<Task>[]
        {
            () => host.KeyAsync("F1", CancellationToken.None),
            () => host.KeyDownAsync("Alt", CancellationToken.None),
            () => host.KeyUpAsync("Ctrl", CancellationToken.None),
            () => host.TypeAsync("forbidden", CancellationToken.None),
            () => host.MoveAsync(10, 20, CancellationToken.None),
            () => host.ScrollAsync(120, CancellationToken.None),
            () => host.MouseClickAsync(10, 20, CancellationToken.None)
        })
            await FaultAsync(operation, "Keyboard recovery required");
    }

    private static async Task FaultAsync(Func<Task> action, string message)
    {
        try { await action(); }
        catch (InvalidOperationException ex) when (ex.Message == message) { return; }
        throw new InvalidOperationException("expected recovery rejection: " + message);
    }

    private static async Task CancelledAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("expected cancellation");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
