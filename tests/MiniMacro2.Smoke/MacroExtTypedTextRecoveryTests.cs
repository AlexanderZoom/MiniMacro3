using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Deterministic, no-OS-input recovery tests for partially executed text callbacks.</summary>
internal static class MacroExtTypedTextRecoveryTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 partial text injection quarantines every physical input kind", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnTypeText += text =>
            {
                trace.Add("type:" + text);
                throw new InvalidOperationException("partial text");
            };
            await ExpectAsync(() => host.TypeAsync("HELLO", CancellationToken.None), "partial text");
            var snapshot = host.InputRecoverySnapshot;
            Need(snapshot.TextInputRecoveryRequired && snapshot.RecoveryQuarantined &&
                snapshot.LocalInputUnavailable && !snapshot.HasHeldKeys &&
                host.HasPotentiallyHeldInput && host.TryAcquireSession() == null,
                "unidentifiable keyboard state must block new admission");
            Need(!host.Capabilities.Contains("keyboard") && !host.Capabilities.Contains("mouse") &&
                host.Capabilities.Contains("screen"), "uncertain text withdraws input permissions only");
            int before = trace.Count;
            await ExpectAsync(() => host.KeyAsync("F1", CancellationToken.None), "Text input recovery required");
            await ExpectAsync(() => host.MoveAsync(5, 6, CancellationToken.None), "Text input recovery required");
            await ExpectAsync(() => host.ScrollAsync(120, CancellationToken.None), "Text input recovery required");
            await ExpectAsync(() => host.MouseClickAsync(5, 6, CancellationToken.None),
                "Text input recovery required");
            Need(trace.Count == before, "quarantine prevents further callbacks");
            Need(await host.PixelAsync(1, 1, CancellationToken.None) == "#123456",
                "read-only pixels remain accessible");
            var registry = Registry();
            var script = new MacroCompiler().Compile("log 'NEVER'\nkey 'F1'\n", registry);
            Need(script.Success, "valid negative script");
            var result = await new MacroRuntime().RunAsync(script.Program!, registry, host);
            Need(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-BUSY" &&
                !trace.Contains("log:NEVER"), "whole script is refused before log and all other effects");
        });

        await check("HOST-03 partial text has no fabricated automatic recovery", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnTypeText += _ => throw new InvalidOperationException("partial text");
            await ExpectAsync(() => host.TypeAsync("X", CancellationToken.None), "partial text");
            await ExpectAsync(() => host.CleanupAsync(CancellationToken.None),
                "Physical input cleanup failed");
            Need(host.InputRecoverySnapshot.TextInputRecoveryRequired,
                "without host verification cleanup must fail closed");
            int attempts = 0;
            Func<bool> verify = () => { attempts++; return attempts >= 2; };
            host.OnRecoverTypedInput += verify;
            await ExpectAsync(() => host.CleanupAsync(CancellationToken.None),
                "Physical input cleanup failed");
            Need(attempts == 1 && host.InputRecoverySnapshot.TextInputRecoveryRequired,
                "negative host verification must preserve uncertain state");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await host.CleanupAsync(cancelled.Token);
            using (var lease = host.TryAcquireSession())
                Need(attempts == 2 && !host.InputRecoverySnapshot.RecoveryQuarantined &&
                    host.Capabilities.Contains("keyboard") && lease != null,
                    "successful host verified cleanup ignores cancellation of originating macro");
            await host.CleanupAsync(CancellationToken.None);
            Need(attempts == 2, "idempotent cleanup does not replay recovery verification");
        });

        await check("HOST-03 cancelled completed text callback still requires verification", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            using var cts = new CancellationTokenSource();
            host.OnTypeText += text => { trace.Add("type:" + text); cts.Cancel(); };
            try { await host.TypeAsync("abc", cts.Token); }
            catch (OperationCanceledException) { }
            Need(host.InputRecoverySnapshot.TextInputRecoveryRequired &&
                trace.SequenceEqual(new[] { "type:abc" }),
                "cancel after external text callback must not erase recovery journal");
            host.OnRecoverTypedInput += () => true;
            await host.CleanupAsync(CancellationToken.None);
            Need(!host.InputRecoverySnapshot.RecoveryQuarantined,
                "verified recovery restores admission after cancelled typing");
        });

        await check("HOST-03 ambiguous typed-text verification cannot unblock keyboard", async () =>
        {
            var host = Host(new List<string>());
            host.OnTypeText += _ => throw new InvalidOperationException("partial text");
            await ExpectAsync(() => host.TypeAsync("x", CancellationToken.None), "partial text");
            int invoked = 0;
            Func<bool> first = () => { invoked++; return true; };
            Func<bool> second = () => { invoked++; return true; };
            host.OnRecoverTypedInput += first;
            host.OnRecoverTypedInput += second;
            await ExpectAsync(() => host.CleanupAsync(CancellationToken.None),
                "Physical input cleanup failed");
            Need(invoked == 0 && host.InputRecoverySnapshot.TextInputRecoveryRequired,
                "multicast verification return values must be refused without invocation");
            host.OnRecoverTypedInput -= second;
            await host.CleanupAsync(CancellationToken.None);
            Need(invoked == 1 && !host.InputRecoverySnapshot.TextInputRecoveryRequired,
                "one explicit verifier can release quarantine");
        });

        await check("HOST-03 normal typed text never requires recovery acknowledgment", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            int recoveryCalls = 0;
            host.OnRecoverTypedInput += () => { recoveryCalls++; return false; };
            host.OnTypeText += text => trace.Add("type:" + text);
            await host.TypeAsync("hello", CancellationToken.None);
            Need(!host.InputRecoverySnapshot.RecoveryQuarantined &&
                !host.InputRecoverySnapshot.TextInputRecoveryRequired,
                "successful text is never misclassified as uncertain");
            await host.CleanupAsync(CancellationToken.None);
            await host.KeyAsync("F1", CancellationToken.None);
            Need(recoveryCalls == 0 && trace.SequenceEqual(new[] { "type:hello", "key:press" }),
                "normal text and later keyboard retain original behavior");
        });
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        AutomationProvider.RegisterAll(registry);
        return registry;
    }

    private static MacroExtEventHost Host(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnTestOut += m => trace.Add("log:" + m);
        host.OnSendKeyboardKey += (keys, action) => trace.Add("key:" + action);
        host.OnMouseMove += (x, y) => trace.Add("move:" + x + "," + y);
        host.OnMouseWheel += (delta, horizontal) => trace.Add("wheel:" + delta);
        host.OnSendMouseKey += (_, action) => trace.Add("mouse:" + action);
        host.OnGetPixel += (_, _) => "#123456";
        return host;
    }

    private static async Task ExpectAsync(Func<Task> operation, string message)
    {
        try { await operation(); }
        catch (InvalidOperationException exception) when (exception.Message == message) { return; }
        throw new InvalidOperationException("Expected exact recovery failure: " + message);
    }

    private static void Need(bool okay, string message)
    {
        if (!okay) throw new InvalidOperationException(message);
    }
}
