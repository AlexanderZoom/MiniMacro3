using System;

namespace MiniMacro2.Automation
{
    /// <summary>
    /// Immutable virtual-desktop rectangle in physical pixels. The origin may be
    /// negative when a secondary monitor is left or above the primary monitor.
    /// Width and height use exclusive upper boundaries. Logical/DPI-scaled
    /// coordinates must be converted by the application before entering Core.
    /// </summary>
    public readonly struct PhysicalPixelBounds
    {
        public int Left { get; }
        public int Top { get; }
        public int Width { get; }
        public int Height { get; }

        public PhysicalPixelBounds(int left, int top, int width, int height)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            // Do not allow endpoints that cannot be represented as Int32 pixel
            // locations; use Int64 arithmetic so validation cannot overflow.
            if ((long)left + width - 1 > int.MaxValue ||
                (long)top + height - 1 > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(width),
                    "Physical desktop coordinates exceed Int32 range");
            Left = left;
            Top = top;
            Width = width;
            Height = height;
        }

        public bool Contains(int x, int y)
            => (long)x - Left >= 0 && (long)x - Left < Width &&
               (long)y - Top >= 0 && (long)y - Top < Height;
    }
}
