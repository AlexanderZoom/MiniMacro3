using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// A physical desktop cursor observation tied to exactly one validated monitor snapshot.
    /// It is not a logical/client coordinate and cannot be created by an application from raw integers.
    /// </summary>
    public sealed class WindowsPhysicalCursorSample
    {
        internal WindowsPhysicalCursorSample(PhysicalMonitorLayout layout, int x, int y)
        {
            Layout = layout;
            X = x;
            Y = y;
        }

        internal PhysicalMonitorLayout Layout { get; }
        public int X { get; }
        public int Y { get; }
    }

    /// <summary>
    /// Read a genuine physical cursor location via GetPhysicalCursorPos. Never synthesize
    /// mouse input, infer a scale factor, or accept DPI-logical cursor coordinates.
    /// An owning application must construct its MacroExtEventHost from the SAME snapshot.
    /// </summary>
    public static class WindowsPhysicalCursor
    {
        public static WindowsPhysicalCursorSample Capture(WindowsPhysicalDesktopSnapshot snapshot) =>
            Capture(snapshot, CancellationToken.None);

        /// <summary>
        /// Observe a native cursor without injecting input. Cancellation is checked
        /// before and after the synchronous Win32 query; it cannot interrupt the
        /// operating system call but no cancelled observation is ever published.
        /// </summary>
        public static WindowsPhysicalCursorSample Capture(
            WindowsPhysicalDesktopSnapshot snapshot, CancellationToken token) =>
            Capture(snapshot, new Win32PhysicalCursorSource(), token);

        internal static WindowsPhysicalCursorSample Capture(WindowsPhysicalDesktopSnapshot snapshot,
            IWindowsPhysicalCursorSource source) => Capture(snapshot, source, CancellationToken.None);

        internal static WindowsPhysicalCursorSample Capture(WindowsPhysicalDesktopSnapshot snapshot,
            IWindowsPhysicalCursorSource source, CancellationToken token)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (source == null) throw new ArgumentNullException(nameof(source));
            token.ThrowIfCancellationRequested();
            if (!source.IsWindows)
                throw new PlatformNotSupportedException("Native Windows physical cursor API required");
            if (!snapshot.Layout.IsCurrentPhysicalDesktop)
                throw new InvalidOperationException("Native physical desktop changed before cursor capture");
            token.ThrowIfCancellationRequested();
            bool success = source.TryGetPhysicalCursorPosition(out int x, out int y);
            // Cancellation wins over a simultaneous native query failure. A
            // cancelled macro must report Cancelled, never an unrelated fault.
            token.ThrowIfCancellationRequested();
            if (!success)
                throw new InvalidOperationException("Native physical cursor query failed");
            // Recheck layout/DPI after the native call: the OS can change scaling
            // while a sampled physical position is being read.
            snapshot.Layout.ValidatePhysical(x, y);
            token.ThrowIfCancellationRequested();
            return new WindowsPhysicalCursorSample(snapshot.Layout, x, y);
        }
    }

    /// <summary>Injectable ONLY for deterministic negative tests; public callers use Win32.</summary>
    internal interface IWindowsPhysicalCursorSource
    {
        bool IsWindows { get; }
        bool TryGetPhysicalCursorPosition(out int x, out int y);
    }

    internal sealed class Win32PhysicalCursorSource : IWindowsPhysicalCursorSource
    {
        public bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        public bool TryGetPhysicalCursorPosition(out int x, out int y)
        {
            bool success = GetPhysicalCursorPos(out CursorPoint result);
            x = success ? result.X : 0;
            y = success ? result.Y : 0;
            return success;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetPhysicalCursorPos(out CursorPoint point);
    }
}
