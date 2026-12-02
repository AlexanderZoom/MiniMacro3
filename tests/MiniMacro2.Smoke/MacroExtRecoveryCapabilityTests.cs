using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Read-only recovery diagnostics and capability-advertisement boundaries.
/// All input subscribers are fake; no native key or mouse event is generated.</summary>
internal static class MacroExtRecoveryCapabilityTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 recovery snapshot is immutable and normal held chords stay supported", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            var old = host.InputRecoverySnapshot;
            Need(!old.LocalInputUnavailable && !old.RecoveryQuarantined &&
                !old.KeyboardRecoveryRequired && !old.MouseReleasePending,
                "fresh host should not report recovery");
            await host.KeyDownAsync("Ctrl", CancellationToken.None);
            var held = host.InputRecoverySnapshot;
            Need(held.HasHeldKeys && held.LocalInputUnavailable && !held.RecoveryQuarantined &&
                host.Capabilities.Contains("keyboard") && host.Capabilities.Contains("mouse"),
                "a normal held modifier blocks new sessions but permits current chord input");
            await host.MoveAsync(11, 12, CancellationToken.None);
            await host.KeyUpAsync("Ctrl", CancellationToken.None);
            var after = host.InputRecoverySnapshot;
            Need(!after.LocalInputUnavailable && !after.RecoveryQuarantined &&
                old.LocalInputUnavailable == false && held.HasHeldKeys &&
                !host.HasPotentiallyHeldInput,
                "earlier immutable snapshots cannot change with later cleanup");
            Need(trace.SequenceEqual(new[] { "key:Ctrl:down", "move:11,12", "key:Ctrl:up" }),
                "legitimate held chord must not be quarantined");
        });

        await check("HOST-03 input callback reports busy snapshot without granting nested input", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            MacroExtInputRecoverySnapshot? during = null;
            host.OnTypeText += _ =>
            {
                during = host.InputRecoverySnapshot;
                Need(during.InputCallbackActive && during.LocalInputUnavailable &&
                    during.TextInputRecoveryRequired && during.RecoveryQuarantined &&
                    !host.Capabilities.Contains("keyboard") && !host.Capabilities.Contains("mouse"),
                    "in-flight text has a provisional recovery journal and no nested input");
            };
            await host.TypeAsync("normal", CancellationToken.None);
            Need(during != null && during.InputCallbackActive &&
                !host.InputRecoverySnapshot.InputCallbackActive &&
                !host.InputRecoverySnapshot.TextInputRecoveryRequired &&
                host.Capabilities.Contains("keyboard") && host.Capabilities.Contains("mouse"),
                "provisional text recovery clears on successful callback completion");
        });

        await check("HOST-03 failed mouse callback withdraws input capabilities without hiding read-only screen", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
            };
            await FaultAsync(() => host.MouseClickAsync(21, 22, CancellationToken.None), "partial click");
            var snapshot = host.InputRecoverySnapshot;
            Need(snapshot.MouseReleasePending && !snapshot.KeyboardRecoveryRequired &&
                snapshot.RecoveryQuarantined && snapshot.LocalInputUnavailable &&
                !host.Capabilities.Contains("keyboard") && !host.Capabilities.Contains("mouse") &&
                host.Capabilities.Contains("screen"),
                "external capability view must not advertise quarantined input");
            var result = await RunAsync(host, "log 'NEVER'\nclick 21,22\n");
            Need(result.Status == MacroRunStatus.Faulted && result.ErrorCode == "MM2-E-HOST-BUSY" &&
                !trace.Contains("log:NEVER"), "session admission blocks the full script before log");
            Need(await host.PixelAsync(21, 22, CancellationToken.None) == "#123456",
                "read-only screen observation remains available during recovery");
            await host.CleanupAsync(CancellationToken.None);
            Need(!host.InputRecoverySnapshot.RecoveryQuarantined &&
                host.Capabilities.Contains("keyboard") && host.Capabilities.Contains("mouse"),
                "successful release restores capabilities");
        });

        await check("HOST-03 keyboard fault removes input capability until cleanup", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            bool fail = true;
            host.OnSendKeyboardKey += (_, action) =>
            {
                if (action == "press" && fail) throw new InvalidOperationException("partial press");
            };
            await FaultAsync(() => host.KeyAsync("Ctrl+S", CancellationToken.None), "partial press");
            var current = host.InputRecoverySnapshot;
            Need(current.KeyboardRecoveryRequired && current.HasHeldKeys &&
                !current.MouseReleasePending && current.RecoveryQuarantined &&
                !host.Capabilities.Contains("keyboard") && !host.Capabilities.Contains("mouse") &&
                host.Capabilities.Contains("screen"), "uncertain chord withdraws input only");
            var res = await RunAsync(host, "log 'NEVER'\nkey 'F1'\n");
            Need(res.Status == MacroRunStatus.Faulted && res.ErrorCode == "MM2-E-HOST-BUSY" &&
                !trace.Contains("log:NEVER"), "host lease already fails before capability check");
            await host.CleanupAsync(CancellationToken.None);
            fail = false;
            Need(host.Capabilities.Contains("keyboard") && !host.InputRecoverySnapshot.LocalInputUnavailable,
                "successful keyboard compensation restores public capability");
            res = await RunAsync(host, "log 'RECOVERED'\nkey 'F1'\n");
            Need(res.Status == MacroRunStatus.Completed && trace.Contains("log:RECOVERED"),
                "full runtime resumes with the same registry and host after recovery");
        });

        await check("HOST-03 failed recovery retry remains hidden until actual success", async () =>
        {
            var trace = new List<string>();
            var host = Host(trace);
            int releases = 0;
            host.OnSendMouseKey += (_, action) =>
            {
                if (action == "click") throw new InvalidOperationException("partial click");
                if (action == "up" && ++releases == 1)
                    throw new InvalidOperationException("failed release");
            };
            await FaultAsync(() => host.MouseClickAsync(21, 22, CancellationToken.None), "partial click");
            await FaultAsync(() => host.CleanupAsync(CancellationToken.None),
                "Physical input cleanup failed");
            Need(host.InputRecoverySnapshot.MouseReleasePending &&
                !host.Capabilities.Contains("mouse") && !host.Capabilities.Contains("keyboard"),
                "failed release cannot restore capabilities prematurely");
            await host.CleanupAsync(CancellationToken.None);
            Need(releases == 2 && !host.InputRecoverySnapshot.LocalInputUnavailable &&
                host.Capabilities.Contains("mouse"), "successful retry restores access exactly once");
        });

        await check("HOST-03 maintenance and shutdown are reflected in observed capabilities", async () =>
        {
            var host = Host(new List<string>());
            Need(host.Capabilities.Contains("keyboard") && host.Capabilities.Contains("screen"),
                "normal capability advertisement");
            using (var maintenance = await host.BeginAdmissionMaintenanceAsync())
            {
                Need(host.InputRecoverySnapshot.Maintenance &&
                    host.InputRecoverySnapshot.LocalInputUnavailable &&
                    !host.Capabilities.Contains("keyboard") &&
                    !host.Capabilities.Contains("mouse") &&
                    !host.Capabilities.Contains("screen"),
                    "maintenance rejects new input and query callbacks");
            }
            Need(!host.InputRecoverySnapshot.Maintenance &&
                host.Capabilities.Contains("keyboard") && host.Capabilities.Contains("screen"),
                "maintenance release restores advertised services");
            await host.ShutdownAsync();
            Need(host.InputRecoverySnapshot.Shutdown &&
                !host.Capabilities.Contains("keyboard") && !host.Capabilities.Contains("screen"),
                "permanent shutdown cannot advertise defunct callbacks");
        });
    }

    private static MacroExtEventHost Host(List<string> trace)
    {
        var host = new MacroExtEventHost();
        host.OnTestOut += message => trace.Add("log:" + message);
        host.OnTypeText += text => trace.Add("type:" + text);
        host.OnSendKeyboardKey += (keys, action) => trace.Add("key:" + string.Join("+", keys) + ":" + action);
        host.OnMouseMove += (x, y) => trace.Add($"move:{x},{y}");
        host.OnMouseWheel += (delta, _) => trace.Add("wheel:" + delta);
        host.OnSendMouseKey += (_, action) => trace.Add("mouse:" + action);
        host.OnGetPixel += (_, _) => "#123456";
        return host;
    }

    private static async Task<MacroRunResult> RunAsync(MacroExtEventHost host, string source)
    {
        var registry = new CommandRegistry();
        AutomationProvider.RegisterAll(registry);
        var program = new MacroCompiler().Compile(source, registry);
        Need(program.Success, "test script compilation");
        return await new MacroRuntime().RunAsync(program.Program!, registry, host);
    }

    private static async Task FaultAsync(Func<Task> action, string message)
    {
        try { await action(); }
        catch (InvalidOperationException ex) when (ex.Message == message) { return; }
        throw new InvalidOperationException("expected fault: " + message);
    }

    private static void Need(bool okay, string message)
    {
        if (!okay) throw new InvalidOperationException(message);
    }
}
