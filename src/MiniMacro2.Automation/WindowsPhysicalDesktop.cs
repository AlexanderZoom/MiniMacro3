using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MiniMacro2.Automation
{
    /// <summary>Native physical monitor provenance supplied by a Windows host, never by Core.</summary>
    public static class WindowsPhysicalDesktop
    {
        /// <summary>
        /// Capture physical rectangles only from a per-monitor-DPI-aware Windows thread.
        /// The returned layout rejects access if the thread's DPI awareness, monitor
        /// regions, device identities or effective DPI values change before a callback.
        /// The host remains responsible for the provenance of input coordinates.
        /// </summary>
        public static PhysicalMonitorLayout Capture() => CaptureSnapshot().Layout;

        /// <summary>Read-only captured native monitor DPI evidence with a guarded layout.</summary>
        public static WindowsPhysicalDesktopSnapshot CaptureSnapshot() =>
            CaptureSnapshot(new Win32DesktopSource());

        internal static PhysicalMonitorLayout Capture(IWindowsDesktopSource source) =>
            CaptureSnapshot(source).Layout;

        internal static WindowsPhysicalDesktopSnapshot CaptureSnapshot(IWindowsDesktopSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (!source.IsWindows) throw new PlatformNotSupportedException("Windows DPI monitor APIs required");
            if (source.ThreadAwareness() != 2 || source.ProcessAwareness() != 2)
                throw new InvalidOperationException("Process and thread must be per-monitor DPI aware to capture physical monitor DPI");
            WindowsMonitorDpi[] baseline = Canonicalize(source.EnumeratePhysicalMonitors());
            if (source.ThreadAwareness() != 2 || source.ProcessAwareness() != 2)
                throw new InvalidOperationException("DPI awareness changed during physical monitor enumeration");
            var bounds = new PhysicalPixelBounds[baseline.Length];
            for (int i = 0; i < baseline.Length; i++) bounds[i] = baseline[i].Bounds;
            var layout = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels,
                () => IsCurrent(source, baseline), bounds);
            return new WindowsPhysicalDesktopSnapshot(layout, baseline);
        }

        private static bool IsCurrent(IWindowsDesktopSource source, WindowsMonitorDpi[] baseline)
        {
            try
            {
                if (!source.IsWindows || source.ThreadAwareness() != 2 || source.ProcessAwareness() != 2) return false;
                WindowsMonitorDpi[] current = Canonicalize(source.EnumeratePhysicalMonitors());
                if (source.ThreadAwareness() != 2 || source.ProcessAwareness() != 2 ||
                    baseline.Length != current.Length) return false;
                for (int i = 0; i < baseline.Length; i++)
                    if (!baseline[i].SameProvenance(current[i])) return false;
                return true;
            }
            catch (Exception e) when (e is InvalidOperationException ||
                e is ArgumentException || e is System.ComponentModel.Win32Exception ||
                e is DllNotFoundException || e is EntryPointNotFoundException ||
                e is OverflowException)
            {
                // An unavailable or changed native probe must deny old coordinates.
                return false;
            }
        }

        private static WindowsMonitorDpi[] Canonicalize(IReadOnlyList<WindowsMonitorDpi> monitors)
        {
            if (monitors == null) throw new InvalidOperationException("Physical monitor enumeration was missing");
            if (monitors.Count == 0 || monitors.Count > 32)
                throw new InvalidOperationException("Physical monitor count outside supported limits");
            var result = new WindowsMonitorDpi[monitors.Count];
            for (int i = 0; i < result.Length; i++) result[i] = monitors[i];
            Array.Sort(result, (a, b) =>
            {
                int left = a.Bounds.Left.CompareTo(b.Bounds.Left);
                if (left != 0) return left;
                int top = a.Bounds.Top.CompareTo(b.Bounds.Top);
                if (top != 0) return top;
                int width = a.Bounds.Width.CompareTo(b.Bounds.Width);
                if (width != 0) return width;
                int height = a.Bounds.Height.CompareTo(b.Bounds.Height);
                return height != 0 ? height : string.CompareOrdinal(a.DeviceName, b.DeviceName);
            });
            return result;
        }
    }

    /// <summary>Internal injectable native boundary; mock tests never invoke Windows input.</summary>
    internal interface IWindowsDesktopSource
    {
        bool IsWindows { get; }
        int ThreadAwareness();
        int ProcessAwareness();
        IReadOnlyList<WindowsMonitorDpi> EnumeratePhysicalMonitors();
    }

    internal sealed class Win32DesktopSource : IWindowsDesktopSource
    {
        public bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public int ThreadAwareness() => GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());

        public int ProcessAwareness() => GetProcessDpiAwareness(IntPtr.Zero, out int awareness) == 0
            ? awareness : -1;

        public IReadOnlyList<WindowsMonitorDpi> EnumeratePhysicalMonitors()
        {
            var monitors = new List<WindowsMonitorDpi>();
            bool invalid = false;
            MonitorProc visitor = (monitor, dc, region, state) =>
            {
                var info = new MonitorInfoEx
                {
                    Size = (uint)Marshal.SizeOf(typeof(MonitorInfoEx)),
                    Device = string.Empty
                };
                if (!GetMonitorInfo(monitor, ref info)) { invalid = true; return false; }
                long width = (long)info.Monitor.Right - info.Monitor.Left;
                long height = (long)info.Monitor.Bottom - info.Monitor.Top;
                if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue ||
                    string.IsNullOrWhiteSpace(info.Device) || monitors.Count == 32)
                {
                    invalid = true;
                    return false;
                }
                // GetDpiForMonitor under SYSTEM_AWARE returns the *primary monitor's*
                // system DPI for EVERY display (real-world HOST-03 finding on Win11).
                // A hidden, one-pixel, PM-aware HWND positioned in this monitor
                // supplies actual effective DPI via GetDpiForWindow instead.
                // No window is shown and no OS input event is generated.
                if (!TryReadEffectiveDpi(monitor, info.Monitor, out uint dpiX, out uint dpiY))
                { invalid = true; return false; }
                try
                {
                    monitors.Add(new WindowsMonitorDpi(
                        new PhysicalPixelBounds(info.Monitor.Left, info.Monitor.Top, (int)width, (int)height),
                        info.Device, dpiX, dpiY));
                    return true;
                }
                catch (ArgumentException) { invalid = true; return false; }
            };
            bool complete = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, visitor, IntPtr.Zero);
            GC.KeepAlive(visitor);
            if (!complete || invalid || monitors.Count == 0)
                throw new InvalidOperationException("Unable to acquire trustworthy native Windows monitor DPI");
            return monitors;
        }

        private static bool TryReadEffectiveDpi(IntPtr monitor, Rect bounds,
            out uint dpiX, out uint dpiY)
        {
            dpiX = 0;
            dpiY = 0;
            // GetDpiForWindow is per-monitor aware; unlike the legacy
            // GetDpiForMonitor, it does not collapse secondary display DPI to
            // the system DPI when invoked under SYSTEM_AWARE.
            if (GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) != 2)
                return false;
            int x = (int)(((long)bounds.Left + bounds.Right) / 2);
            int y = (int)(((long)bounds.Top + bounds.Bottom) / 2);
            // Standard built-in STATIC window class; WS_POPUP without WS_VISIBLE.
            // This window is never displayed, focused, or sent user input.
            IntPtr hwnd = CreateWindowEx(0, "STATIC", null, 0x80000000,
                x, y, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) return false;
            bool success = false;
            try
            {
                // Ensure DPI truly belongs to the target HMONITOR and the HWND
                // inherited per-monitor awareness. Reject any virtualized HWND.
                if (MonitorFromWindow(hwnd, 0) == monitor &&
                    GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd)) == 2)
                {
                    uint dpi = GetDpiForWindow(hwnd);
                    if (dpi != 0) { dpiX = dpi; dpiY = dpi; success = true; }
                }
            }
            finally
            {
                if (!DestroyWindow(hwnd)) success = false;
                if (GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) != 2)
                    success = false;
            }
            if (!success) { dpiX = 0; dpiY = 0; }
            return success;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public uint Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Device;
        }

        private delegate bool MonitorProc(IntPtr monitor, IntPtr hdc, IntPtr unused, IntPtr data);

        [DllImport("user32.dll", EntryPoint = "GetThreadDpiAwarenessContext")]
        private static extern IntPtr GetThreadDpiAwarenessContext();

        [DllImport("user32.dll", EntryPoint = "GetAwarenessFromDpiAwarenessContext")]
        private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "EnumDisplayMonitors")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr rect, MonitorProc callback, IntPtr data);

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

        [DllImport("shcore.dll", EntryPoint = "GetProcessDpiAwareness")]
        private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string className, string? windowName,
            uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu,
            IntPtr instance, IntPtr param);

        [DllImport("user32.dll", EntryPoint = "GetWindowDpiAwarenessContext")]
        private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);

        [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll", EntryPoint = "MonitorFromWindow")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", EntryPoint = "DestroyWindow", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);
    }
}
