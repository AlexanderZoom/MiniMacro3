# Physical desktop coordinate admission (RUN000099)

The independent `MiniMacro2.Automation` assembly now accepts a **host-owned,
immutable** `PhysicalMonitorLayout` as well as the older optional
`PhysicalPixelBounds` rectangle. The two contracts coexist; the original public
constructors and MiniMacro2 language syntax are unchanged.

```csharp
var layout = new PhysicalMonitorLayout(ScreenCoordinateUnits.PhysicalPixels,
    new PhysicalPixelBounds(-1920, -150, 1280, 1080),
    new PhysicalPixelBounds(0, 0, 1920, 1080));
var host = new MacroExtEventHost(layout, maxPendingSessions: 3);
// Subscribe the application's real physical-coordinate callback handlers.
```

The union of separately declared monitor rectangles is authoritative, not the
bounding box: `( -1, 150 )` lies in an empty monitor gap and cannot cause a
mouse or pixel callback. Negative coordinates and exclusive upper bounds work.
The caller's monitor array is copied; overlaps, zero dimensions, empty layouts,
unknown units and oversized monitor lists are rejected before execution.

The application must explicitly declare `ScreenCoordinateUnits.PhysicalPixels`.
If its source coordinates come from a DPI-scaled UI, it must declare
`DpiLogicalPixels` and **not** pass them directly: the host withholds the mouse
and screen capabilities, so any script requiring `move`, `click` or `pixel`
fails runtime preflight before *all* script host effects, including preceding
`log`. Direct adapter calls with logical units also reject before callbacks.
No implicit DPI multiplication/rounding is attempted.

**Important bound:** raw script coordinates are numeric and cannot carry
proof of their true provenance. A dishonest/incorrect host declaring physical
units for logical values may still submit *in-range* incorrect numbers. Native
Windows DPI-awareness verification, the real source-to-physical mapping and
per-monitor OS query remain **NOT_EXECUTED**, so `HOST-03` remains PARTIAL
rather than falsely claiming end-to-end real monitor safety.

Headless positive/negative smoke checks cover mixed negative-origin monitors,
real gaps, preflight denial for three input operations, callback non-invocation,
array immutability, overlap rejection and direct-call boundaries. Core has no
Windows, Automation or FastFingers dependency.
