using System;
using System.Collections.Generic;

namespace MiniMacro2.Automation
{
    /// <summary>The coordinate units declared by the owning application, not inferred from numeric values.</summary>
    public enum ScreenCoordinateUnits
    {
        PhysicalPixels = 0,
        DpiLogicalPixels = 1
    }

    /// <summary>
    /// Immutable host-owned physical monitor regions. A desktop's rectangular bounding box
    /// can contain empty gaps; a point in such a gap must never reach an input callback.
    /// An application declaring logical/DPI-scaled coordinates must convert them before
    /// creating a physical-input session; MiniMacro2 never guesses a DPI scale.
    /// </summary>
    public sealed class PhysicalMonitorLayout
    {
        private const int MaximumMonitors = 32;
        private readonly PhysicalPixelBounds[] _monitors;
        private readonly Func<bool>? _currentPhysicalDesktop;

        public ScreenCoordinateUnits InputUnits { get; }
        public bool AcceptsPhysicalPixels => InputUnits == ScreenCoordinateUnits.PhysicalPixels;

        /// <summary>Conservative preflight for the current native DPI/map identity.</summary>
        public bool IsCurrentPhysicalDesktop => AcceptsPhysicalPixels &&
            (_currentPhysicalDesktop == null || _currentPhysicalDesktop());

        public PhysicalMonitorLayout(ScreenCoordinateUnits inputUnits, params PhysicalPixelBounds[] monitors)
            : this(inputUnits, null, monitors) { }

        internal PhysicalMonitorLayout(ScreenCoordinateUnits inputUnits,
            Func<bool>? currentPhysicalDesktop, params PhysicalPixelBounds[] monitors)
        {
            if (inputUnits != ScreenCoordinateUnits.PhysicalPixels &&
                inputUnits != ScreenCoordinateUnits.DpiLogicalPixels)
                throw new ArgumentOutOfRangeException(nameof(inputUnits));
            if (monitors == null) throw new ArgumentNullException(nameof(monitors));
            if (monitors.Length == 0 || monitors.Length > MaximumMonitors)
                throw new ArgumentOutOfRangeException(nameof(monitors));
            _monitors = (PhysicalPixelBounds[])monitors.Clone();
            for (int i = 0; i < _monitors.Length; i++)
            {
                if (_monitors[i].Width <= 0 || _monitors[i].Height <= 0)
                    throw new ArgumentException("Monitor bounds must be initialized", nameof(monitors));
                for (int j = 0; j < i; j++)
                    if (Overlaps(_monitors[i], _monitors[j]))
                        throw new ArgumentException("Physical monitor areas overlap", nameof(monitors));
            }
            InputUnits = inputUnits;
            _currentPhysicalDesktop = currentPhysicalDesktop;
        }

        /// <summary>Returns a read-only view backed by the constructor's private copy.</summary>
        public IReadOnlyList<PhysicalPixelBounds> Monitors => Array.AsReadOnly(_monitors);

        public bool Contains(int x, int y)
        {
            if (!AcceptsPhysicalPixels) return false;
            foreach (PhysicalPixelBounds monitor in _monitors)
                if (monitor.Contains(x, y)) return true;
            return false;
        }

        /// <summary>Reject logical coordinates even when numerically inside the physical desktop.</summary>
        public void ValidatePhysical(int x, int y)
        {
            if (!AcceptsPhysicalPixels)
                throw new InvalidOperationException("Host coordinates must be physical pixels, not DPI logical pixels");
            // For a native Windows snapshot, changing the calling thread's DPI context
            // or the monitor topology invalidates the entire physical coordinate map.
            // Never silently apply a stale or logically virtualized coordinate.
            if (!IsCurrentPhysicalDesktop)
                throw new InvalidOperationException("Native physical desktop provenance changed");
            if (!Contains(x, y))
                throw new InvalidOperationException("Physical coordinates are outside declared monitor areas");
        }

        private static bool Overlaps(PhysicalPixelBounds a, PhysicalPixelBounds b)
            => (long)a.Left < (long)b.Left + b.Width &&
               (long)b.Left < (long)a.Left + a.Width &&
               (long)a.Top < (long)b.Top + b.Height &&
               (long)b.Top < (long)a.Top + a.Height;
    }
}
