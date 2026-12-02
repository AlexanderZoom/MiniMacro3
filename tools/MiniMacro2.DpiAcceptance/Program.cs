using System.Runtime.InteropServices;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

// Explicitly launched on an owner's real Windows desktop. All callbacks below
// are in-memory only: the program never moves a cursor or synthesizes input.
internal static class Program
{
    private const int NotExecuted = 3;

    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2 || (args[0] != "probe" && args[0] != "watch" && args[0] != "ci-native"))
        {
            Console.Error.WriteLine("Usage: MiniMacro2.DpiAcceptance probe | watch <seconds:5..120> | ci-native");
            return 2;
        }
        int watchSeconds = 0;
        if (args[0] == "watch" && (args.Length != 2 ||
            !int.TryParse(args[1], out watchSeconds) || watchSeconds is < 5 or > 120))
            return 2;
        if (args[0] != "watch" && args.Length != 1) return 2;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Console.WriteLine("HOST03_NATIVE_NOT_EXECUTED: real Windows desktop required");
            return NotExecuted;
        }
        try
        {
            // This changes ONLY the test process' DPI context. It does not change
            // desktop scaling, move input devices, or configure other processes.
            if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
            {
                Console.WriteLine("HOST03_NATIVE_NOT_EXECUTED: process DPI context unavailable");
                return NotExecuted;
            }
            Console.WriteLine("MONITOR_DPI_SOURCE=PER_MONITOR_AWARE_GET_DPI_FOR_WINDOW");
            WindowsPhysicalDesktopSnapshot snapshot = WindowsPhysicalDesktop.CaptureSnapshot();
            Console.WriteLine("MONITOR_COUNT=" + snapshot.Monitors.Count +
                " MIXED_EFFECTIVE_DPI=" + snapshot.HasMixedEffectiveDpi);
            foreach (WindowsMonitorDpi monitor in snapshot.Monitors)
                Console.WriteLine("MONITOR_RECT=" + monitor.Bounds.Left + "," +
                    monitor.Bounds.Top + "," + monitor.Bounds.Width + "," +
                    monitor.Bounds.Height + " DPI=" + monitor.EffectiveDpiX + "," +
                    monitor.EffectiveDpiY + " DEVICE=" + monitor.DeviceName);
            // A hosted Windows runner normally has one virtual display, which
            // CANNOT certify the real mixed-DPI hardware acceptance criterion.
            // Still exercise native user32 P/Invoke, GetDpiForWindow and
            // GetPhysicalCursorPos with real OS coordinates and mock-only effects.
            // Success is an ABI integration gate, NOT HOST-03 acceptance.
            if (args[0] != "ci-native" &&
                (snapshot.Monitors.Count < 2 || !snapshot.HasMixedEffectiveDpi))
            {
                Console.WriteLine("HOST03_MIXED_DPI_NOT_EXECUTED: physical mixed-scale displays not detected");
                return NotExecuted;
            }
            if (!ReadOnlyCallbacksPass(snapshot)) return 1;
            if (!PhysicalCursorScriptPass(snapshot)) return 1;
            if (!MockTypedTextRecoveryPass(snapshot)) return 1;
            if (args[0] == "ci-native")
            {
                Console.WriteLine("HOST03_CI_WINDOWS_NATIVE_ABI_PASS: genuine user32 reads, in-memory mock callbacks only");
                Console.WriteLine("HOST03_PHYSICAL_MIXED_DPI_NOT_VERIFIED: hosted runner is not physical owner evidence");
                return 0;
            }
            if (args[0] == "probe")
            {
                Console.WriteLine("HOST03_REAL_DPI_SNAPSHOT_AND_MOCK_CALLBACKS_PASS");
                Console.WriteLine("HOST03_SCALE_CHANGE_NOT_EXECUTED: run watch during owner-initiated scaling change");
                return 0;
            }
            return WatchForNativeDpiChange(snapshot, TimeSpan.FromSeconds(watchSeconds));
        }
        catch (Exception error) when (error is InvalidOperationException ||
            error is PlatformNotSupportedException || error is DllNotFoundException ||
            error is EntryPointNotFoundException)
        {
            Console.Error.WriteLine("HOST03_NATIVE_NOT_EXECUTED: " + error.GetType().Name);
            return NotExecuted;
        }
    }

    private static bool ReadOnlyCallbacksPass(WindowsPhysicalDesktopSnapshot snapshot)
    {
        var host = new MacroExtEventHost(snapshot.Layout);
        int effects = 0;
        host.OnMouseMove += (_, _) => effects++;
        host.OnSendMouseKey += (_, _) => effects++;
        host.OnMouseWheel += (_, _) => effects++;
        host.OnGetPixel += (_, _) => { effects++; return "#112233"; };
        foreach (WindowsMonitorDpi monitor in snapshot.Monitors)
        {
            int x = monitor.Bounds.Left;
            int y = monitor.Bounds.Top;
            host.MoveAsync(x, y, CancellationToken.None).GetAwaiter().GetResult();
            host.MouseClickAsync(x, y, CancellationToken.None).GetAwaiter().GetResult();
            string color = host.PixelAsync(x, y, CancellationToken.None).GetAwaiter().GetResult();
            if (color != "#112233") return false;
            host.ScrollAsync(120, CancellationToken.None).GetAwaiter().GetResult();
        }
        // Move=1, Click=2 (move + button), Pixel=1, Wheel=1.
        // Treat a different callback count as a real negative result.
        int expected = snapshot.Monitors.Count * 5;
        if (effects != expected)
        {
            Console.Error.WriteLine("HOST03_MOCK_CALLBACK_COUNT_FAIL: expected=" +
                expected + " actual=" + effects);
            return false;
        }
        try
        {
            host.MoveAsync(int.MaxValue, int.MaxValue, CancellationToken.None)
                .GetAwaiter().GetResult();
            return false;
        }
        catch (InvalidOperationException) { }
        if (effects != expected)
        {
            Console.Error.WriteLine("HOST03_INVALID_COORDINATE_CALLBACK_LEAK: expected=" +
                expected + " actual=" + effects);
            return false;
        }
        // This is the critical end-to-end Windows coordinate-origin check:
        // sample the actual cursor with GetPhysicalCursorPos (not GetCursorPos or
        // GetDpiForMonitor), and pass it to in-memory callbacks on THIS snapshot.
        WindowsPhysicalCursorSample physical = WindowsPhysicalCursor.Capture(snapshot);
        host.MoveAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
        host.MouseClickAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
        string sampled = host.PixelAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
        if (sampled != "#112233" || effects != expected + 4)
        {
            Console.Error.WriteLine("HOST03_REAL_CURSOR_CALLBACK_FAIL");
            return false;
        }
        var wrongHost = new MacroExtEventHost(WindowsPhysicalDesktop.CaptureSnapshot().Layout);
        int wrongEffects = 0;
        wrongHost.OnMouseMove += (_, _) => wrongEffects++;
        try
        {
            wrongHost.MoveAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_CROSS_SNAPSHOT_CURSOR_ADMITTED");
            return false;
        }
        catch (InvalidOperationException) { }
        if (wrongEffects != 0 || effects != expected + 4) return false;
        Console.WriteLine("HOST03_REAL_PHYSICAL_CURSOR_SAMPLE=" + physical.X + "," + physical.Y);
        Console.WriteLine("HOST03_REAL_CURSOR_TO_MOCK_HOST_PASS: no actual OS input");
        // Optional strict production entrypoint: even in-range numeric coordinates
        // cannot prove physical origin. An OS-generated sample is required.
        var strict = MacroExtEventHost.CreateStrictCursorHost(snapshot);
        int strictEffects = 0;
        strict.OnMouseMove += (_, _) => strictEffects++;
        strict.OnSendMouseKey += (_, _) => strictEffects++;
        strict.OnMouseWheel += (_, _) => strictEffects++;
        strict.OnGetPixel += (_, _) => { strictEffects++; return "#112233"; };
        try
        {
            strict.MoveAsync(physical.X, physical.Y, CancellationToken.None)
                .GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_STRICT_RAW_COORDINATES_ADMITTED");
            return false;
        }
        catch (InvalidOperationException) { }
        try
        {
            strict.ScrollAsync(120, CancellationToken.None).GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_STRICT_RAW_WHEEL_ADMITTED");
            return false;
        }
        catch (InvalidOperationException) { }
        if (strictEffects != 0) return false;
        strict.MoveAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
        strict.MouseClickAsync(physical, CancellationToken.None).GetAwaiter().GetResult();
        strict.ScrollAsync(physical, 120, CancellationToken.None).GetAwaiter().GetResult();
        if (strict.PixelAsync(physical, CancellationToken.None).GetAwaiter().GetResult() != "#112233" ||
            strictEffects != 5)
        {
            Console.Error.WriteLine("HOST03_STRICT_CURSOR_MOCK_CALLBACKS_FAIL");
            return false;
        }
        Console.WriteLine("HOST03_STRICT_CURSOR_ORIGIN_PASS: numeric rejected, OS sample accepted");
        // Owner-hardware check for the public cancellable source. This only
        // observes the real cursor; it never injects mouse input.
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                WindowsPhysicalCursor.Capture(snapshot, cancelled.Token);
                Console.Error.WriteLine("HOST03_CANCELLED_NATIVE_CAPTURE_ADMITTED");
                return false;
            }
            catch (OperationCanceledException) { }
        }
        if (strictEffects != 5)
        {
            Console.Error.WriteLine("HOST03_CANCELLED_CAPTURE_CALLBACK_LEAK");
            return false;
        }
        Console.WriteLine("HOST03_CANCELLED_CURSOR_CAPTURE_DENIED: no mock input effect");
        return true;
    }

    private static bool PhysicalCursorScriptPass(WindowsPhysicalDesktopSnapshot snapshot)
    {
        // Real Windows coordinate acquisition, but every host callback below
        // remains an in-memory trace. No OS input injection is performed.
        var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
        var events = new List<string>();
        host.OnMouseMove += (_, _) => events.Add("move");
        host.OnSendMouseKey += (_, action) => events.Add("mouse:" + action);
        host.OnMouseWheel += (_, _) => events.Add("wheel");
        host.OnGetPixel += (_, _) => { events.Add("pixel"); return "#123456"; };
        host.OnTestOut += message => events.Add("log:" + message);
        var registry = new CommandRegistry();
        PhysicalCursorCommands.Register(registry);
        var compiled = new MacroCompiler().Compile(
            "cursormove\ncursorclick\ncursorscroll 120\nlocal c = cursorpixel()\nlog c\n", registry);
        if (!compiled.Success)
        {
            Console.Error.WriteLine("HOST03_CURSOR_SCRIPT_COMPILE_FAIL");
            return false;
        }
        var outcome = new MacroRuntime().RunAsync(compiled.Program!, registry, host)
            .GetAwaiter().GetResult();
        if (outcome.Status != MacroRunStatus.Completed ||
            !events.SequenceEqual(new[] { "move", "move", "mouse:click", "wheel", "pixel", "log:#123456" }))
        {
            Console.Error.WriteLine("HOST03_CURSOR_SCRIPT_RUNTIME_FAIL: " + outcome.Status);
            return false;
        }
        // Registering older coordinate commands never grants the strict host
        // raw screen-coordinate capabilities. Preflight must deny before log.
        AutomationProvider.Register(registry, host);
        var raw = new MacroCompiler().Compile("log 'never'\nclick 100,100\n", registry);
        if (!raw.Success)
        {
            Console.Error.WriteLine("HOST03_RAW_SCRIPT_COMPILE_FAIL");
            return false;
        }
        var denied = new MacroRuntime().RunAsync(raw.Program!, registry, host)
            .GetAwaiter().GetResult();
        if (denied.Status != MacroRunStatus.CapabilityMissing || events.Count != 6)
        {
            Console.Error.WriteLine("HOST03_RAW_SCRIPT_PREFLIGHT_FAIL: " + denied.Status);
            return false;
        }
        Console.WriteLine("HOST03_OS_CURSOR_SCRIPT_E2E_PASS: no OS input; strict raw preflight denied");
        return true;
    }

    private static bool MockTypedTextRecoveryPass(WindowsPhysicalDesktopSnapshot snapshot)
    {
        // Hardware-derived layout, but all callbacks remain in-process mock
        // events: no typing, key release or cursor movement is sent to Windows.
        var host = new MacroExtEventHost(snapshot.Layout);
        int inputEffects = 0;
        host.OnMouseMove += (_, _) => inputEffects++;
        host.OnTypeText += _ => throw new InvalidOperationException("mock partial text");
        try
        {
            host.TypeAsync("mock", CancellationToken.None).GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_PARTIAL_TEXT_NOT_DETECTED");
            return false;
        }
        catch (InvalidOperationException ex) when (ex.Message == "mock partial text") { }
        if (!host.InputRecoverySnapshot.TextInputRecoveryRequired ||
            !host.InputRecoverySnapshot.RecoveryQuarantined)
            return false;
        var rectangle = snapshot.Monitors[0].Bounds;
        try
        {
            host.MoveAsync(rectangle.Left, rectangle.Top, CancellationToken.None)
                .GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_UNCERTAIN_TEXT_ALLOWED_MOUSE");
            return false;
        }
        catch (InvalidOperationException ex) when (ex.Message == "Text input recovery required") { }
        try
        {
            host.CleanupAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.Error.WriteLine("HOST03_UNVERIFIED_TEXT_CLEANUP_ALLOWED");
            return false;
        }
        catch (InvalidOperationException ex) when (ex.Message == "Physical input cleanup failed") { }
        if (inputEffects != 0 || !host.InputRecoverySnapshot.TextInputRecoveryRequired)
            return false;
        host.OnRecoverTypedInput += () => true; // mock host verifies its own mock state
        host.CleanupAsync(CancellationToken.None).GetAwaiter().GetResult();
        host.MoveAsync(rectangle.Left, rectangle.Top, CancellationToken.None)
            .GetAwaiter().GetResult();
        if (inputEffects != 1 || host.InputRecoverySnapshot.RecoveryQuarantined)
            return false;
        Console.WriteLine("HOST03_TYPED_TEXT_RECOVERY_MOCK_PASS: no OS input");
        return true;
    }

    private static int WatchForNativeDpiChange(WindowsPhysicalDesktopSnapshot baseline, TimeSpan window)
    {
        var host = new MacroExtEventHost(baseline.Layout);
        var strictHost = MacroExtEventHost.CreateStrictCursorHost(baseline);
        int strictCallbacks = 0;
        strictHost.OnMouseMove += (_, _) => strictCallbacks++;
        strictHost.OnMouseWheel += (_, _) => strictCallbacks++;
        WindowsPhysicalCursorSample cursorBeforeChange = WindowsPhysicalCursor.Capture(baseline);
        int callbacks = 0;
        host.OnMouseMove += (_, _) => callbacks++;
        host.OnMouseWheel += (_, _) => callbacks++;
        var start = DateTime.UtcNow;
        var first = baseline.Monitors[0].Bounds;
        while (DateTime.UtcNow - start < window)
        {
            Thread.Sleep(250);
            try { baseline.Layout.ValidatePhysical(first.Left, first.Top); }
            catch (InvalidOperationException)
            {
                try
                {
                    host.MoveAsync(first.Left, first.Top, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Console.Error.WriteLine("HOST03_FAIL: stale physical callback admitted");
                    return 1;
                }
                catch (InvalidOperationException) { }
                // Scrolling has no X/Y parameter, but must also be denied when
                // captured DPI topology no longer matches native provenance.
                try
                {
                    host.ScrollAsync(120, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Console.Error.WriteLine("HOST03_FAIL: stale wheel callback admitted");
                    return 1;
                }
                catch (InvalidOperationException) { }
                if (callbacks != 0) return 1;
                try
                {
                    host.MoveAsync(cursorBeforeChange, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Console.Error.WriteLine("HOST03_FAIL: stale real cursor sample admitted");
                    return 1;
                }
                catch (InvalidOperationException) { }
                try
                {
                    WindowsPhysicalCursor.Capture(baseline);
                    Console.Error.WriteLine("HOST03_FAIL: newly captured cursor from stale baseline");
                    return 1;
                }
                catch (InvalidOperationException) { }
                if (callbacks != 0) return 1;
                try
                {
                    strictHost.MoveAsync(cursorBeforeChange, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Console.Error.WriteLine("HOST03_FAIL: strict host accepted stale OS sample");
                    return 1;
                }
                catch (InvalidOperationException) { }
                try
                {
                    strictHost.ScrollAsync(cursorBeforeChange, 120, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    Console.Error.WriteLine("HOST03_FAIL: strict wheel accepted stale OS sample");
                    return 1;
                }
                catch (InvalidOperationException) { }
                if (strictCallbacks != 0) return 1;
                WindowsPhysicalDesktopSnapshot current = WindowsPhysicalDesktop.CaptureSnapshot();
                bool geometryStable = current.Monitors.Count == baseline.Monitors.Count;
                bool dpiChanged = false;
                for (int i = 0; geometryStable && i < current.Monitors.Count; i++)
                {
                    WindowsMonitorDpi a = baseline.Monitors[i], b = current.Monitors[i];
                    geometryStable = a.DeviceName == b.DeviceName &&
                        a.Bounds.Left == b.Bounds.Left && a.Bounds.Top == b.Bounds.Top &&
                        a.Bounds.Width == b.Bounds.Width && a.Bounds.Height == b.Bounds.Height;
                    dpiChanged |= a.EffectiveDpiX != b.EffectiveDpiX ||
                        a.EffectiveDpiY != b.EffectiveDpiY;
                }
                if (geometryStable && dpiChanged)
                {
                    Console.WriteLine("HOST03_REAL_DPI_DRIFT_GUARD_PASS: no mock input effect");
                    return 0;
                }
                Console.WriteLine("HOST03_TOPOLOGY_CHANGED: no callback, same-rectangle DPI drift not demonstrated");
                return NotExecuted;
            }
        }
        Console.WriteLine("HOST03_DPI_DRIFT_NOT_OBSERVED");
        return NotExecuted;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);
}
