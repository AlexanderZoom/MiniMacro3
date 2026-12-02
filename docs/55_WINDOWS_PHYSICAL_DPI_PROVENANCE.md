# MiniMacro2 — native Windows physical-coordinate provenance (RUN000101)

`MiniMacro2.Automation.WindowsPhysicalDesktop.Capture()` is an **optional, host-owned Windows boundary**, not part of `MiniMacro2.Core`. It reads the active thread's Win32 DPI-awareness context (`GetThreadDpiAwarenessContext`, `GetAwarenessFromDpiAwarenessContext`), requires **per-monitor DPI awareness** (v1 or v2), enumerates `GetMonitorInfoW` rectangles with `EnumDisplayMonitors`, and returns a `PhysicalMonitorLayout` for `MacroExtEventHost`.

```csharp
// In a Windows host whose process and input thread are already per-monitor DPI aware:
var physical = WindowsPhysicalDesktop.Capture();
var host = new MacroExtEventHost(physical);
// Attach real host event handlers before executing the script.
```

## Safety contract

- The caller must arrange DPI-awareness in its Windows manifest/process/thread. MiniMacro2 **never changes** process DPI awareness, guesses a scale, or converts a logical coordinate into a physical coordinate.
- A system-DPI-aware, DPI-unaware, non-Windows or unqueryable thread **fails closed**. Capturing a map on one aware thread and executing an input callback on another with a different DPI context also fails closed.
- Before `move`, `click` and `pixel`, the host re-reads the current DPI-awareness and the physical monitor rectangles; a display topology change, enumeration error or changed DPI context rejects the operation **before an external callback**. A `click` rechecks after its movement callback and before pressing the button.
- Rectangles may start at negative screen coordinates; holes between separate monitor rectangles are not valid destinations. Monitor rectangles are immutable snapshots and cannot be silently updated. The host should capture a new layout and create a new session after a monitor topology change.
- The runtime must still supply **physical** coordinates. A logical coordinate numerically inside a physical rectangle is fundamentally indistinguishable from a physical coordinate by number alone. This API does not establish a trusted origin for arbitrary application input.
- `PhysicalMonitorLayout.Contains()` is only a geometric query; **`ValidatePhysical()` is the enforcing authorization check**. Application code must not mistake a successful `Contains()` for current DPI provenance.
- Native callbacks are optional services. No real keyboard, mouse or pixel calls occur inside `WindowsPhysicalDesktop`; the owning application alone implements `MacroExtEventHost` callbacks and permissions.

## Evidence and remaining work

The deterministic headless test suite exercises negative-origin monitors, gaps, unknown DPI awareness, non-Windows, invalid/overlapping native monitor regions, dynamic monitor changes, Win32 enumeration failure and changed DPI context between move and click. These tests deliberately use an injected native boundary, **not an actual Windows display**. A native Windows runner on real multi-monitor mixed-DPI hardware is still required for the positive part of `HOST-03`; do not mark the 76-ID criterion DONE on Linux mock evidence alone. `CMP-04` / `CMP-06` still require real historical assembly and legacy traces, respectively.
