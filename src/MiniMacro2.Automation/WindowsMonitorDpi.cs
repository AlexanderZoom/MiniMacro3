using System;

namespace MiniMacro2.Automation
{
    /// <summary>Read-only native monitor identity, physical region and effective DPI.</summary>
    public readonly struct WindowsMonitorDpi
    {
        public PhysicalPixelBounds Bounds { get; }
        public string DeviceName { get; }
        public uint EffectiveDpiX { get; }
        public uint EffectiveDpiY { get; }

        public WindowsMonitorDpi(PhysicalPixelBounds bounds, string deviceName,
            uint effectiveDpiX, uint effectiveDpiY)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
                throw new ArgumentException("Monitor rectangle must be initialized", nameof(bounds));
            if (string.IsNullOrWhiteSpace(deviceName))
                throw new ArgumentException("Native monitor device name is required", nameof(deviceName));
            if (effectiveDpiX == 0 || effectiveDpiY == 0)
                throw new ArgumentOutOfRangeException(nameof(effectiveDpiX), "Native DPI must be positive");
            Bounds = bounds;
            DeviceName = deviceName;
            EffectiveDpiX = effectiveDpiX;
            EffectiveDpiY = effectiveDpiY;
        }

        internal bool SameProvenance(WindowsMonitorDpi other) =>
            Bounds.Left == other.Bounds.Left && Bounds.Top == other.Bounds.Top &&
            Bounds.Width == other.Bounds.Width && Bounds.Height == other.Bounds.Height &&
            DeviceName == other.DeviceName && EffectiveDpiX == other.EffectiveDpiX &&
            EffectiveDpiY == other.EffectiveDpiY;
    }
}
