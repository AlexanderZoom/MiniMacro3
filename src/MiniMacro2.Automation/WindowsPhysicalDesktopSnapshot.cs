using System;
using System.Collections.Generic;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// A captured Windows physical desktop with DPI evidence. The evidence is an
    /// immutable observation, not authorization to ignore Layout.ValidatePhysical.
    /// </summary>
    public sealed class WindowsPhysicalDesktopSnapshot
    {
        private readonly WindowsMonitorDpi[] _monitors;
        internal WindowsPhysicalDesktopSnapshot(PhysicalMonitorLayout layout, WindowsMonitorDpi[] monitors)
        {
            Layout = layout ?? throw new ArgumentNullException(nameof(layout));
            _monitors = (WindowsMonitorDpi[])monitors.Clone();
        }

        public PhysicalMonitorLayout Layout { get; }
        public IReadOnlyList<WindowsMonitorDpi> Monitors => Array.AsReadOnly(_monitors);
        public bool HasMixedEffectiveDpi
        {
            get
            {
                if (_monitors.Length < 2) return false;
                for (int i = 1; i < _monitors.Length; i++)
                    if (_monitors[i].EffectiveDpiX != _monitors[0].EffectiveDpiX ||
                        _monitors[i].EffectiveDpiY != _monitors[0].EffectiveDpiY)
                        return true;
                return false;
            }
        }
    }
}
