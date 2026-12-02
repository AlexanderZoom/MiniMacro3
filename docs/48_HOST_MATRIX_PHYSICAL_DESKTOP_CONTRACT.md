# MiniMacro2 — headless host matrix and physical desktop boundary (RUN000093)

## Separation of concerns

`MiniMacro2.Core` does not import Automation, `System.Windows.Forms`, WPF or
FastFingers. `MiniMacro2.Automation` offers the optional host command pack and
`MacroExtEventHost` event-shaped adapter; the application alone controls
subscriptions, permission, actual input injection, DPI conversion and window
matching. The headless tests do not inject real input or query the desktop.

## Physical pixels and multiple monitors

All `click`, `move` and `pixel` arguments denote **physical virtual-desktop
pixel coordinates**, not logical coordinates in a DPI-scaled UI framework.
Negative X/Y are legal when monitors appear to the left/above the primary.
`PhysicalPixelBounds(left, top, width, height)` is an immutable optional guard:
all three commands reject coordinates outside that rectangle before calling a
mouse or pixel handler. Right/bottom edges are exclusive; invalid dimensions
and Int32-overflowing endpoints are refused at construction.

```csharp
var desktop = new PhysicalPixelBounds(-1920, -120, 3840, 1200);
var host = new MacroExtEventHost(maxPendingSessions: 3, physicalBounds: desktop);
// The application must register its event handlers, including the real
// physical-pixel coordinate mapping, before using the runtime.
```

The default constructor remains compatible and does **not** provide a desktop
boundary. Bounds **cannot** identify a mistaken DPI/logical-to-physical
conversion if both values happen to fall inside the rectangle; the application
must use a DPI-aware native API and convert before calling this adapter.
The type does not query actual monitors and does not certify native DPI
correctness, which is outside the independent library's headless tests.

## Command/capability contracts

- `key "Ctrl+S"` and held-key variants validate known portable key names.
  Unknown keys and duplicate modifiers fail before any keyboard event.
- `rule("Ready")` returns `bool`, `ocr("Region")` returns text. Missing
  or ambiguous host callbacks produce a fault or `CapabilityMissing`, never
  a silently fabricated readiness or OCR result.
- `sr_execute` and `sr_result` transmit the legacy synthetic callback
  arguments in order, without requiring or loading FastFingers.
- `pixel(x,y)` requires `#RRGGBB`; bad values cannot reach a log as colors.
  Case of the hexadecimal digits is preserved.
- `window_active("Title")` delegates string matching to the application.
  The mock test uses an **explicit case-sensitive exact-title policy**;
  no operating-system matching policy is assumed by Core.
- Per-run capability snapshot and host interface admission reject missing
  dependencies before *any* script host action, even those preceding the
  inaccessible command.

## Evidence and remaining limits

`HostMatrixConformanceTests` checks nine grouped positive/negative headless
scenarios. `CoreConsumer` is an independent C# app compiled without any
Automation reference. Build, tests and CLI must be evaluated on the *exact
published GitHub SHA*; a successful static check alone is not a native PASS.
No Windows GUI, real OCR engine, real mouse, real Screen Rule service or actual
multi-monitor DPI measurement is claimed as tested.
