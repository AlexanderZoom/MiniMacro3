using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Mocked operating-system cursor source; never produces actual mouse input.</summary>
internal static class WindowsPhysicalCursorTests
{
    private sealed class Desktop : IWindowsDesktopSource
    {
        public bool IsWindows { get; set; } = true;
        public int Awareness { get; set; } = 2;
        public int ThreadAwareness() => Awareness;
        public int ProcessAwareness() => Awareness;
        public readonly List<WindowsMonitorDpi> Monitors = new List<WindowsMonitorDpi>
        {
            new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 1920, 1080), "PRIMARY", 144, 144),
            new WindowsMonitorDpi(new PhysicalPixelBounds(-1680, 30, 1680, 1050), "LEFT", 96, 96)
        };
        public IReadOnlyList<WindowsMonitorDpi> EnumeratePhysicalMonitors() => Monitors.ToArray();
    }

    private sealed class Cursor : IWindowsPhysicalCursorSource
    {
        public bool IsWindows { get; set; } = true;
        public bool Succeeds { get; set; } = true;
        public int X { get; set; }
        public int Y { get; set; }
        public Action? OnSample { get; set; }
        public int Calls { get; private set; }
        public bool TryGetPhysicalCursorPosition(out int x, out int y)
        {
            Calls++;
            x = X;
            y = Y;
            OnSample?.Invoke();
            return Succeeds;
        }
    }

    private static void Need(bool value, string diagnostic)
    {
        if (!value) throw new InvalidOperationException(diagnostic);
    }

    private static void Deny(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is InvalidOperationException ||
            e is PlatformNotSupportedException || e is OperationCanceledException ||
            e is ArgumentNullException)
        {
            return;
        }
        throw new InvalidOperationException("Untrusted physical cursor operation was accepted");
    }

    private static void NeedCancelled(Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Cancelled cursor capture did not report cancellation");
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 native physical cursor origin to in-memory host callbacks", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = -1600, Y = 90 };
            WindowsPhysicalCursorSample sample = WindowsPhysicalCursor.Capture(snapshot, cursor);
            Need(sample.X == -1600 && sample.Y == 90 && cursor.Calls == 1,
                "negative physical screen origin preserved without DPI scaling");
            var trace = new List<string>();
            var host = new MacroExtEventHost(snapshot.Layout);
            host.OnMouseMove += (x, y) => trace.Add($"move:{x}:{y}");
            host.OnSendMouseKey += (button, action) => trace.Add($"click:{button}:{action}");
            host.OnGetPixel += (x, y) => { trace.Add($"pixel:{x}:{y}"); return "#aabbcc"; };
            await host.MoveAsync(sample, CancellationToken.None);
            await host.MouseClickAsync(sample, CancellationToken.None);
            Need(await host.PixelAsync(sample, CancellationToken.None) == "#aabbcc", "pixel reply");
            Need(trace.Count == 4 && trace[0] == "move:-1600:90" &&
                trace[1] == "move:-1600:90" && trace[2] == "click:left:click" &&
                trace[3] == "pixel:-1600:90", "real-source mock E2E preserves coordinate units");
        });

        await check("HOST-03 cursor source failures, gaps and DPI drift fail closed", () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var source = new Cursor { X = 3, Y = 4, IsWindows = false };
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            Need(source.Calls == 0, "no native call outside Windows");
            source.IsWindows = true;
            source.Succeeds = false;
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            source.Succeeds = true;
            source.X = -1;
            source.Y = 0; // A gap between the two physical monitors.
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            source.X = int.MaxValue;
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            source.X = 5;
            source.Y = 5;
            source.OnSample = () => desktop.Monitors[0] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "PRIMARY", 120, 120);
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            source.OnSample = null;
            Deny(() => WindowsPhysicalCursor.Capture(snap, source));
            return Task.CompletedTask;
        });

        await check("HOST-03 physical cursor cancellation aborts before and after OS sampling", () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = 10, Y = 20 };
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            NeedCancelled(() => WindowsPhysicalCursor.Capture(snapshot, cursor, cancelled.Token));
            Need(cursor.Calls == 0, "pre-cancelled capture must not query native coordinates");

            using var during = new CancellationTokenSource();
            cursor.OnSample = during.Cancel;
            NeedCancelled(() => WindowsPhysicalCursor.Capture(snapshot, cursor, during.Token));
            Need(cursor.Calls == 1, "cancelled post-OS-query capture must not publish a sample");

            // Even if the native query itself fails concurrently, cancellation
            // is the final classification (not an InvalidOperation fault).
            using var failedDuring = new CancellationTokenSource();
            cursor.Succeeds = false;
            cursor.OnSample = failedDuring.Cancel;
            NeedCancelled(() => WindowsPhysicalCursor.Capture(snapshot, cursor, failedDuring.Token));
            Need(cursor.Calls == 2, "post-query cancellation runs on native failure path");

            cursor.Succeeds = true;
            cursor.OnSample = null;
            WindowsPhysicalCursorSample next = WindowsPhysicalCursor.Capture(
                snapshot, cursor, CancellationToken.None);
            Need(next.X == 10 && next.Y == 20 && cursor.Calls == 3,
                "successful later capture stays independent of cancelled observation");
            return Task.CompletedTask;
        });

        await check("HOST-03 strict host refuses cancelled origin sample before callbacks", () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var source = new Cursor { X = 15, Y = 20 };
            using var cancel = new CancellationTokenSource();
            source.OnSample = cancel.Cancel;
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            int effects = 0;
            host.OnMouseMove += (_, _) => effects++;
            host.OnSendMouseKey += (_, _) => effects++;
            Deny(() =>
            {
                WindowsPhysicalCursorSample sample = WindowsPhysicalCursor.Capture(
                    snapshot, source, cancel.Token);
                host.MouseClickAsync(sample, cancel.Token).GetAwaiter().GetResult();
            });
            Need(effects == 0 && !host.HasPotentiallyHeldInput,
                "no mouse effect or recovery debt after cancelled cursor capture");
            return Task.CompletedTask;
        });

        await check("HOST-03 cursor-derived click blocks native DPI drift after first mock move", () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            WindowsPhysicalCursorSample point = WindowsPhysicalCursor.Capture(
                snapshot, new Cursor { X = 100, Y = 100 });
            var host = new MacroExtEventHost(snapshot.Layout);
            int moves = 0;
            int buttons = 0;
            host.OnMouseMove += (_, _) =>
            {
                moves++;
                desktop.Monitors[0] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(0, 0, 1920, 1080), "PRIMARY", 192, 192);
            };
            host.OnSendMouseKey += (_, _) => buttons++;
            Deny(() => host.MouseClickAsync(point, CancellationToken.None).GetAwaiter().GetResult());
            Need(moves == 1 && buttons == 0,
                "recheck after move prevents a button effect after native DPI drift");
            return Task.CompletedTask;
        });

        await check("HOST-03 origin-bound cursor samples refuse cross-host, stale DPI and cancellation", () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var source = new Cursor { X = 50, Y = 50 };
            WindowsPhysicalCursorSample sample = WindowsPhysicalCursor.Capture(snap, source);
            int effects = 0;
            var host = new MacroExtEventHost(snap.Layout);
            host.OnMouseMove += (_, _) => effects++;
            host.OnSendMouseKey += (_, _) => effects++;
            host.OnGetPixel += (_, _) => { effects++; return "#123456"; };
            var foreign = new MacroExtEventHost(WindowsPhysicalDesktop.CaptureSnapshot(desktop).Layout);
            foreign.OnMouseMove += (_, _) => effects++;
            foreign.OnSendMouseKey += (_, _) => effects++;
            foreign.OnGetPixel += (_, _) => { effects++; return "#123456"; };
            Deny(() => foreign.MoveAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => foreign.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => foreign.PixelAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                Deny(() => host.MoveAsync(sample, cancelled.Token).GetAwaiter().GetResult());
            }
            desktop.Monitors[1] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(-1680, 30, 1680, 1050), "LEFT", 120, 120);
            Deny(() => host.MoveAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.PixelAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Need(effects == 0, "no callbacks from foreign/stale/cancelled physical samples");
            return Task.CompletedTask;
        });

        await check("HOST-03 strict native host rejects ambiguous raw mouse/pixel coordinates", () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            int callbacks = 0;
            host.OnMouseMove += (_, _) => callbacks++;
            host.OnSendMouseKey += (_, _) => callbacks++;
            host.OnMouseWheel += (_, _) => callbacks++;
            host.OnGetPixel += (_, _) => { callbacks++; return "#112233"; };
            // In-bounds values are deliberately used: an integer alone cannot
            // certify whether its provenance is physical or DPI-logical.
            Deny(() => host.MoveAsync(50, 60, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.MouseClickAsync(50, 60, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.PixelAsync(50, 60, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAsync(120, CancellationToken.None).GetAwaiter().GetResult());
            Need(!System.Linq.Enumerable.Contains(host.Capabilities, "mouse") &&
                !System.Linq.Enumerable.Contains(host.Capabilities, "screen") && callbacks == 0,
                "strict host refuses numeric coordinate origin and hides script capabilities");
            return Task.CompletedTask;
        });

        await check("HOST-03 strict host accepts trusted physical sample for all four input queries", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var sample = WindowsPhysicalCursor.Capture(snapshot, new Cursor { X = -1600, Y = 110 });
            var events = new List<string>();
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            host.OnMouseMove += (x, y) => events.Add($"move:{x}:{y}");
            host.OnSendMouseKey += (button, action) => events.Add($"click:{button}:{action}");
            host.OnMouseWheel += (delta, horizontal) => events.Add($"wheel:{delta}:{horizontal}");
            host.OnGetPixel += (x, y) => { events.Add($"pixel:{x}:{y}"); return "#abcdef"; };
            await host.MoveAsync(sample, CancellationToken.None);
            await host.MouseClickAsync(sample, CancellationToken.None);
            await host.ScrollAsync(sample, 120, CancellationToken.None);
            Need(await host.PixelAsync(sample, CancellationToken.None) == "#abcdef", "trusted pixel result");
            Need(events.Count == 5 && events[0] == "move:-1600:110" &&
                events[1] == "move:-1600:110" && events[2] == "click:left:click" &&
                events[3] == "wheel:120:False" && events[4] == "pixel:-1600:110",
                "only trusted physical positions drive read-only mock callbacks");
        });

        await check("HOST-03 strict host denies cross-snapshot, cancel and DPI drift", () =>
        {
            var desktop = new Desktop();
            var initial = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var host = MacroExtEventHost.CreateStrictCursorHost(initial);
            var sample = WindowsPhysicalCursor.Capture(initial, new Cursor { X = 150, Y = 150 });
            int callbacks = 0;
            host.OnMouseMove += (_, _) => callbacks++;
            host.OnSendMouseKey += (_, _) => callbacks++;
            host.OnMouseWheel += (_, _) => callbacks++;
            host.OnGetPixel += (_, _) => { callbacks++; return "#010203"; };
            var unrelated = WindowsPhysicalCursor.Capture(
                WindowsPhysicalDesktop.CaptureSnapshot(desktop), new Cursor { X = 150, Y = 150 });
            Deny(() => host.MoveAsync(unrelated, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.MouseClickAsync(unrelated, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAsync(unrelated, 1, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.PixelAsync(unrelated, CancellationToken.None).GetAwaiter().GetResult());
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Deny(() => host.ScrollAsync(sample, 1, cancel.Token).GetAwaiter().GetResult());
            }
            desktop.Monitors[0] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "PRIMARY", 192, 192);
            Deny(() => host.MoveAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAsync(sample, 1, CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.PixelAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Need(callbacks == 0 && !host.HasPotentiallyHeldInput,
                "no effects or recovery journal after invalid strict sample");
            return Task.CompletedTask;
        });

        await check("HOST-03 strict verified click quarantines uncertain mouse and safely recovers", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var sample = WindowsPhysicalCursor.Capture(snapshot, new Cursor { X = 40, Y = 70 });
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            var trace = new List<string>();
            host.OnMouseMove += (x, y) => trace.Add($"move:{x}:{y}");
            host.OnSendMouseKey += (_, action) =>
            {
                trace.Add("mouse:" + action);
                if (action == "click") throw new InvalidOperationException("partial injected click");
            };
            Deny(() => host.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Need(host.HasPotentiallyHeldInput && host.TryAcquireSession() == null,
                "failed trusted callback retains release ownership and blocks admission");
            Deny(() => host.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Need(trace.Count == 2, "retry forbidden before a second physical move");
            await host.CleanupAsync(CancellationToken.None);
            Need(!host.HasPotentiallyHeldInput && trace.Count == 3 && trace[2] == "mouse:up",
                "cleanup releases potentially held mouse click without new user input");
            using var admitted = host.TryAcquireSession();
            Need(admitted != null, "host reopens after verified cleanup");
        });

        await check("HOST-03 quarantined cursor actions do not query OS position before recovery", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = -1600, Y = 80 };
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot, cursor);
            var trace = new List<string>();
            host.OnMouseMove += (x, y) => trace.Add($"move:{x},{y}");
            host.OnMouseWheel += (delta, _) => trace.Add("wheel:" + delta);
            host.OnGetPixel += (_, _) => "#123456";
            host.OnSendMouseKey += (_, action) =>
            {
                trace.Add("mouse:" + action);
                if (action == "click") throw new InvalidOperationException("partial click");
            };
            Deny(() => host.ClickAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Need(host.HasPotentiallyHeldInput && cursor.Calls == 1,
                "failed strict click retains recovery latch");
            Need(host.InputRecoverySnapshot.MouseReleasePending &&
                host.InputRecoverySnapshot.RecoveryQuarantined &&
                !host.Capabilities.Contains("physicalcursor.move") &&
                !host.Capabilities.Contains("physicalcursor.click") &&
                !host.Capabilities.Contains("physicalcursor.scroll") &&
                host.Capabilities.Contains("physicalcursor.pixel"),
                "strict cursor input capabilities vanish during uncertain mouse recovery");
            int before = cursor.Calls;
            Deny(() => host.MoveAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ClickAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAtCursorAsync(120, CancellationToken.None).GetAwaiter().GetResult());
            Need(cursor.Calls == before && trace.SequenceEqual(new[]
                { "move:-1600,80", "mouse:click" }),
                "uncertain button refuses native queries and all direct input effects");
            Need(await host.PixelAtCursorAsync(CancellationToken.None) == "#123456" &&
                cursor.Calls == before + 1, "pure cursor pixel observation remains allowed");
            await host.CleanupAsync(CancellationToken.None);
            await host.MoveAtCursorAsync(CancellationToken.None);
            Need(cursor.Calls == before + 2 && trace.Last() == "move:-1600,80" &&
                !host.HasPotentiallyHeldInput &&
                host.Capabilities.Contains("physicalcursor.move") &&
                host.Capabilities.Contains("physicalcursor.click") &&
                host.Capabilities.Contains("physicalcursor.scroll"),
                "native cursor sampling and capabilities resume only after safe release");
        });

        await check("HOST-03 uncertain text blocks strict native cursor sampling until verified", async () =>
        {
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(new Desktop());
            var cursor = new Cursor { X = -1600, Y = 80 };
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot, cursor);
            int effects = 0;
            host.OnTypeText += _ => throw new InvalidOperationException("partial text");
            host.OnMouseMove += (_, _) => effects++;
            host.OnMouseWheel += (_, _) => effects++;
            host.OnSendMouseKey += (_, _) => effects++;
            host.OnGetPixel += (_, _) => "#112233";
            Deny(() => host.TypeAsync("abc", CancellationToken.None).GetAwaiter().GetResult());
            Need(host.InputRecoverySnapshot.TextInputRecoveryRequired && cursor.Calls == 0 &&
                !host.Capabilities.Contains("physicalcursor.move") &&
                !host.Capabilities.Contains("physicalcursor.click") &&
                !host.Capabilities.Contains("physicalcursor.scroll") &&
                host.Capabilities.Contains("physicalcursor.pixel"),
                "typed-text fault conservatively withdraws physical cursor input capabilities");
            Deny(() => host.MoveAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ClickAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAtCursorAsync(120, CancellationToken.None).GetAwaiter().GetResult());
            Need(cursor.Calls == 0 && effects == 0,
                "unresolved typed text must be rejected before any OS cursor query");
            Need(await host.PixelAtCursorAsync(CancellationToken.None) == "#112233" &&
                cursor.Calls == 1, "pure cursor observation stays available");
            host.OnRecoverTypedInput += () => true;
            await host.CleanupAsync(CancellationToken.None);
            await host.MoveAtCursorAsync(CancellationToken.None);
            Need(cursor.Calls == 2 && effects == 1 && !host.HasPotentiallyHeldInput,
                "native cursor actions resume only after explicit host verification");
        });

        await check("HOST-03 failed keyboard injection blocks physical cursor OS queries", async () =>
        {
            var desktop = new Desktop();
            var snap = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var cursor = new Cursor { X = -1600, Y = 80 };
            var host = MacroExtEventHost.CreateStrictCursorHost(snap, cursor);
            int effects = 0;
            host.OnSendKeyboardKey += (_, action) =>
            {
                effects++;
                if (action == "press") throw new InvalidOperationException("partial key press");
            };
            host.OnMouseMove += (_, _) => effects++;
            host.OnSendMouseKey += (_, _) => effects++;
            host.OnMouseWheel += (_, _) => effects++;
            host.OnGetPixel += (_, _) => "#112233";
            Deny(() => host.KeyAsync("Ctrl+S", CancellationToken.None).GetAwaiter().GetResult());
            Need(host.HasPotentiallyHeldInput && cursor.Calls == 0 && effects == 1,
                "failed keyboard callback leaves cursor unsampled and host quarantined");
            Need(host.InputRecoverySnapshot.KeyboardRecoveryRequired &&
                !host.Capabilities.Contains("physicalcursor.move") &&
                !host.Capabilities.Contains("physicalcursor.click") &&
                host.Capabilities.Contains("physicalcursor.pixel"),
                "uncertain keyboard fault hides cursor input but preserves observation");
            Deny(() => host.MoveAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ClickAtCursorAsync(CancellationToken.None).GetAwaiter().GetResult());
            Deny(() => host.ScrollAtCursorAsync(120, CancellationToken.None).GetAwaiter().GetResult());
            Need(cursor.Calls == 0 && effects == 1,
                "unsafe keys prevent native cursor acquisition and other physical input");
            Need(await host.PixelAtCursorAsync(CancellationToken.None) == "#112233" &&
                cursor.Calls == 1, "read-only physical pixel query stays observational");
            await host.CleanupAsync(CancellationToken.None);
            await host.MoveAtCursorAsync(CancellationToken.None);
            Need(cursor.Calls == 2 && effects == 4 && !host.HasPotentiallyHeldInput,
                "physical cursor actions resume after keyboard release completes");
        });

        await check("HOST-03 strict click rechecks changed DPI between movement and button", () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var sample = WindowsPhysicalCursor.Capture(snapshot, new Cursor { X = 35, Y = 60 });
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            int moves = 0;
            int buttons = 0;
            host.OnMouseMove += (_, _) =>
            {
                moves++;
                desktop.Monitors[0] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(0, 0, 1920, 1080), "PRIMARY", 168, 168);
            };
            host.OnSendMouseKey += (_, _) => buttons++;
            Deny(() => host.MouseClickAsync(sample, CancellationToken.None).GetAwaiter().GetResult());
            Need(moves == 1 && buttons == 0 && !host.HasPotentiallyHeldInput,
                "DPI drift after move cancels click without creating false button ownership");
            return Task.CompletedTask;
        });

        await check("HOST-03 strict host denies script at capability preflight before log", async () =>
        {
            var desktop = new Desktop();
            var snapshot = WindowsPhysicalDesktop.CaptureSnapshot(desktop);
            var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
            int effects = 0;
            host.OnTestOut += _ => effects++;
            host.OnMouseMove += (_, _) => effects++;
            host.OnSendMouseKey += (_, _) => effects++;
            host.OnMouseWheel += (_, _) => effects++;
            host.OnGetPixel += (_, _) => { effects++; return "#ffffff"; };
            var registry = new CommandRegistry();
            AutomationProvider.Register(registry, host);
            var compiled = new MacroCompiler().Compile("log 'forbidden'\nclick 50, 60\n", registry);
            Need(compiled.Success, "strict source still valid MiniMacro2 grammar");
            var outcome = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Need(outcome.Status == MacroRunStatus.CapabilityMissing && effects == 0,
                "untyped script cannot silently acquire a trusted physical pointer");
            var pixel = new MacroCompiler().Compile("log 'forbidden'\nlocal v = pixel(50,60)\n", registry);
            Need(pixel.Success, "pixel call syntax is valid");
            var pixelResult = await new MacroRuntime().RunAsync(pixel.Program!, registry, host);
            Need(pixelResult.Status == MacroRunStatus.CapabilityMissing && effects == 0,
                "untyped script pixel read also fails preflight before all effects");
        });
    }
}
