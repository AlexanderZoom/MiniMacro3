using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>
/// Win32 physical-provenance acceptance with a deterministic native boundary.
/// These checks never require monitors or invoke operating-system input.
/// </summary>
internal static class WindowsPhysicalDesktopTests
{
    private sealed class FakeNative : IWindowsDesktopSource
    {
        public bool IsWindows { get; set; } = true;
        public int Awareness { get; set; } = 2;
        public int ProcessDpi { get; set; } = 2;
        public bool FailEnumeration { get; set; }
        public int EnumerationCount { get; private set; }
        public List<WindowsMonitorDpi> Monitors { get; } = new List<WindowsMonitorDpi>();
        public Action? DuringEnumeration { get; set; }

        public int ThreadAwareness() => Awareness;
        public int ProcessAwareness() => ProcessDpi;

        public IReadOnlyList<WindowsMonitorDpi> EnumeratePhysicalMonitors()
        {
            EnumerationCount++;
            if (FailEnumeration) throw new InvalidOperationException("native enumeration failed");
            DuringEnumeration?.Invoke();
            return Monitors.ToArray();
        }
    }

    private static FakeNative Desktop()
    {
        var native = new FakeNative();
        native.Monitors.Add(new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 1920, 1080), "DISPLAY-A", 96, 96));
        native.Monitors.Add(new WindowsMonitorDpi(new PhysicalPixelBounds(-1280, -100, 1280, 1024), "DISPLAY-B", 144, 144));
        return native;
    }

    private static void Need(bool okay, string reason)
    {
        if (!okay) throw new InvalidOperationException(reason);
    }

    private static void Rejected(Action action)
    {
        try
        {
            action();
            throw new InvalidOperationException("Unsafe Windows DPI provenance was accepted");
        }
        catch (InvalidOperationException e) when (e.Message != "Unsafe Windows DPI provenance was accepted") { }
        catch (PlatformNotSupportedException) { }
        catch (ArgumentException) { }
    }

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("HOST-03 Win32 per-monitor DPI capture and negative virtual origins", () =>
        {
            var fake = Desktop();
            var layout = WindowsPhysicalDesktop.Capture(fake);
            Need(layout.InputUnits == ScreenCoordinateUnits.PhysicalPixels &&
                layout.Contains(-1280, -100) && layout.Contains(1919, 1079), "physical endpoints");
            Need(!layout.Contains(-1281, -100) && !layout.Contains(-1, 1000) &&
                !layout.Contains(1920, 1079), "physical gaps and exclusive bounds");
            layout.ValidatePhysical(-10, 0);
            // EnumDisplayMonitors ordering can change without physical movement.
            fake.Monitors.Reverse();
            layout.ValidatePhysical(10, 0);
            Need(fake.EnumerationCount >= 3, "native monitor topology rechecked before physical access");
            Rejected(() => layout.ValidatePhysical(-1, 1000));
            return Task.CompletedTask;
        });

        await check("HOST-03 deny missing native Windows or non-per-monitor DPI context", () =>
        {
            var fake = Desktop();
            fake.IsWindows = false;
            Rejected(() => WindowsPhysicalDesktop.Capture(fake));
            Need(fake.EnumerationCount == 0, "unsupported OS must never attempt Win32 enumeration");
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Rejected(() => WindowsPhysicalDesktop.Capture());
            fake.IsWindows = true;
            foreach (int dpiAwareness in new[] { -1, 0, 1, 3 })
            {
                fake.Awareness = dpiAwareness;
                Rejected(() => WindowsPhysicalDesktop.Capture(fake));
            }
            Need(fake.EnumerationCount == 0, "system-aware and unaware are unsafe");
            fake.Awareness = 2;
            fake.DuringEnumeration = () => fake.Awareness = 1;
            Rejected(() => WindowsPhysicalDesktop.Capture(fake));
            return Task.CompletedTask;
        });

        await check("HOST-03 deny topology drift, enumeration faults and DPI context drift", () =>
        {
            var fake = Desktop();
            var layout = WindowsPhysicalDesktop.Capture(fake);
            fake.Monitors[1] = new WindowsMonitorDpi(new PhysicalPixelBounds(-1280, -100, 1280, 1025), "DISPLAY-B", 144, 144);
            Rejected(() => layout.ValidatePhysical(10, 10));
            fake = Desktop();
            layout = WindowsPhysicalDesktop.Capture(fake);
            fake.Awareness = 1;
            Rejected(() => layout.ValidatePhysical(10, 10));
            fake.Awareness = 2;
            fake.FailEnumeration = true;
            Rejected(() => layout.ValidatePhysical(10, 10));
            fake = Desktop();
            fake.Monitors.Add(new WindowsMonitorDpi(new PhysicalPixelBounds(100, 100, 50, 50), "DISPLAY-C", 96, 96));
            Rejected(() => WindowsPhysicalDesktop.Capture(fake));
            fake = Desktop();
            fake.Monitors.Clear();
            Rejected(() => WindowsPhysicalDesktop.Capture(fake));
            return Task.CompletedTask;
        });

        await check("HOST-03 physical native guard blocks stale move click and pixel callbacks", async () =>
        {
            var fake = Desktop();
            var host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(fake));
            var observed = new List<string>();
            host.OnMouseMove += (x, y) => observed.Add("MOVE:" + x + ":" + y);
            host.OnSendMouseKey += (key, action) => observed.Add("CLICK:" + key + ":" + action);
            host.OnGetPixel += (x, y) => { observed.Add("PIXEL"); return "#abcdef"; };
            await host.MouseClickAsync(-20, 10, CancellationToken.None);
            Need(observed.Count == 2 && observed[0] == "MOVE:-20:10" &&
                observed[1] == "CLICK:left:click", "normal physical move and button order");
            fake.Monitors[0] = new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 1280, 720), "DISPLAY-A", 96, 96);
            Rejected(() => host.MoveAsync(10, 10, CancellationToken.None).GetAwaiter().GetResult());
            Rejected(() => host.MouseClickAsync(10, 10, CancellationToken.None).GetAwaiter().GetResult());
            Rejected(() => host.PixelAsync(10, 10, CancellationToken.None).GetAwaiter().GetResult());
            Need(observed.Count == 2, "no native callbacks after monitor topology drift");
        });

        await check("HOST-03 immutable native mixed-effective-DPI evidence", () =>
        {
            var native = Desktop();
            WindowsPhysicalDesktopSnapshot snapshot = WindowsPhysicalDesktop.CaptureSnapshot(native);
            Need(snapshot.HasMixedEffectiveDpi && snapshot.Monitors.Count == 2,
                "native mixed-DPI evidence requires distinct attached monitor values");
            Need(snapshot.Monitors[0].DeviceName == "DISPLAY-B" &&
                snapshot.Monitors[0].EffectiveDpiX == 144 &&
                snapshot.Monitors[1].EffectiveDpiX == 96, "stable ordered monitor evidence");
            native.Monitors.Clear();
            Need(snapshot.Monitors.Count == 2, "captured native monitor snapshot must be immutable");
            Rejected(() => snapshot.Layout.ValidatePhysical(10, 10));
            var singleNative = new FakeNative();
            singleNative.Monitors.Add(new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 100, 100), "ONLY", 96, 96));
            Need(!WindowsPhysicalDesktop.CaptureSnapshot(singleNative).HasMixedEffectiveDpi,
                "single monitor is not a mixed-DPI acceptance environment");
            Rejected(() => new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 10, 10), "X", 0, 96));
            Rejected(() => new WindowsMonitorDpi(new PhysicalPixelBounds(0, 0, 10, 10), "", 96, 96));
            return Task.CompletedTask;
        });

        await check("HOST-03 monitor effective-DPI and device identity drift deny callbacks", async () =>
        {
            var native = Desktop();
            var host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(native));
            int operations = 0;
            host.OnMouseMove += (_, _) => operations++;
            host.OnSendMouseKey += (_, _) => operations++;
            host.OnMouseWheel += (_, _) => operations++;
            host.OnGetPixel += (_, _) => { operations++; return "#ffffff"; };
            await host.MoveAsync(5, 5, CancellationToken.None);
            Need(operations == 1, "baseline physical monitor callbacks");
            native.Monitors[0] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "DISPLAY-A", 120, 120);
            Rejected(() => host.MoveAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Rejected(() => host.MouseClickAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Rejected(() => host.PixelAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Rejected(() => host.ScrollAsync(120, CancellationToken.None).GetAwaiter().GetResult());
            Need(operations == 1, "same rectangles with changed effective DPI must block every mouse callback");
            native = Desktop();
            host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(native));
            host.OnMouseMove += (_, _) => operations++;
            native.Monitors[0] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(0, 0, 1920, 1080), "REPLACED", 96, 96);
            Rejected(() => host.MoveAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Need(operations == 1, "monitor identity replacement must block callbacks");
            return;
        });

        await check("HOST-03 process awareness change and DPI drift inside click deny button", () =>
        {
            var native = Desktop();
            native.ProcessDpi = 1;
            Rejected(() => WindowsPhysicalDesktop.Capture(native));
            native.ProcessDpi = 2;
            var host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(native));
            int moves = 0;
            int clicks = 0;
            host.OnMouseMove += (_, _) =>
            {
                moves++;
                native.Monitors[1] = new WindowsMonitorDpi(
                    new PhysicalPixelBounds(-1280, -100, 1280, 1024), "DISPLAY-B", 168, 168);
            };
            host.OnSendMouseKey += (_, _) => clicks++;
            Rejected(() => host.MouseClickAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Need(moves == 1 && clicks == 0, "native DPI drift between movement and click denies button");
            native = Desktop();
            host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(native));
            host.OnMouseMove += (_, _) => moves++;
            native.ProcessDpi = 0;
            Rejected(() => host.MoveAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Need(moves == 1, "native process awareness drift denies callback");
            return Task.CompletedTask;
        });

        await check("HOST-03 stale native DPI prevents entire macro before first log", async () =>
        {
            var native = Desktop();
            var host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(native));
            var trace = new List<string>();
            host.OnTestOut += trace.Add;
            host.OnMouseMove += (_, _) => trace.Add("MOVE");
            host.OnSendMouseKey += (_, _) => trace.Add("CLICK");
            host.OnMouseWheel += (_, _) => trace.Add("WHEEL");
            host.OnGetPixel += (_, _) => { trace.Add("PIXEL"); return "#ffffff"; };
            Need(host.Capabilities.Contains("mouse") && host.Capabilities.Contains("screen"),
                "fresh native physical desktop capabilities");
            native.Monitors[1] = new WindowsMonitorDpi(
                new PhysicalPixelBounds(-1280, -100, 1280, 1024), "DISPLAY-B", 192, 192);
            Need(!host.Capabilities.Contains("mouse") && !host.Capabilities.Contains("screen"),
                "stale native physical desktop must not advertise capabilities");
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var compiled = new MacroCompiler().Compile("log 'never'\nmove 5, 5\n", registry);
            Need(compiled.Success && compiled.Program != null, "native stale preflight compile");
            var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Need(result.Status == MacroRunStatus.CapabilityMissing && trace.Count == 0,
                "stale DPI must block all macro effects, including prior log");
        });

        await check("HOST-03 recheck physical DPI after mouse move before pressing button", () =>
        {
            var fake = Desktop();
            var host = new MacroExtEventHost(WindowsPhysicalDesktop.Capture(fake));
            int moves = 0;
            int clicks = 0;
            host.OnMouseMove += (x, y) =>
            {
                moves++;
                fake.Awareness = 1;
            };
            host.OnSendMouseKey += (key, action) => clicks++;
            Rejected(() => host.MouseClickAsync(5, 5, CancellationToken.None).GetAwaiter().GetResult());
            Need(moves == 1 && clicks == 0, "DPI drift inside move cannot press mouse button");
            return Task.CompletedTask;
        });
    }
}
