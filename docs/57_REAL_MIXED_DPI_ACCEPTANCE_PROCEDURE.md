# Windows mixed-DPI physical-host acceptance procedure (post-RUN000102)

The existing HOST-03 matrix entry remains PARTIAL until native evidence from a
**real multi-monitor session with distinct effective DPI settings** is available.
CI virtual single-monitor and injected mocks do not satisfy this requirement.
The Core library remains OS-independent; this test tool depends only on Automation.

## What was strengthened

`WindowsPhysicalDesktop.CaptureSnapshot()` snapshots the Win32 monitor device
identity, physical rectangle and effective X/Y DPI and returns an immutable
`WindowsPhysicalDesktopSnapshot` plus a guarded `PhysicalMonitorLayout`.
The guard rechecks process- AND thread-level per-monitor DPI awareness, monitor
identities, rectangles and effective DPI before physical mouse/screen callbacks,
including between move and button dispatch. Capture fails closed when Win32
provenance or any DPI query is unavailable. Neither Capture nor the Core library
changes DPI settings or synthesizes input.

The native monitor DPI query now uses **GetDpiForWindow** on an invisible
one-pixel `STATIC` HWND, positioned in each physical HMONITOR. `MonitorFromWindow`
and `GetWindowDpiAwarenessContext` must confirm the intended display and
per-monitor awareness before its DPI value can be trusted. The temporary HWND
is destroyed synchronously, with errors failing closed. It never becomes
visible or receives injected input. This change fixes an owner-reproduced
Win11 failure in the previous implementation: `GetDpiForMonitor` called under
a temporary SYSTEM_AWARE thread returned the primary monitor DPI (144) for
both a 150% and a 100% display, producing a false negative. The new method
still requires native owner-hardware verification; it is not an automatic PASS.

## Run manually on owner's Windows 10/11 hardware

The test project changes only its own *process* DPI-awareness to per-monitor v2.
Do not use it inside an existing application with HWNDs. It never calls a real
mouse, keyboard, OCR, screen-capture or click callback.

```
dotnet run --project tools/MiniMacro2.DpiAcceptance -c Release -- probe
dotnet run --project tools/MiniMacro2.DpiAcceptance -c Release -- watch 60
```

`probe` prints native monitor count, physical rectangles, device names and
reported effective DPI, exercises mock move/click/pixel/wheel host callbacks at
each native monitor's origin (5 total per monitor: move 1, click 2, pixel 1,
wheel 1), and verifies that an out-of-range coordinate cannot trigger a callback.
The monitored DPI-drift negative checks reject both stale move and wheel effects.
`watch` additionally samples an immutable baseline for up to 60 seconds. While
running it, the owner can change one monitor's Windows scaling. An observed
DPI change *with unchanged geometry/identity* must block callbacks for the
old layout. A topology change or missing observed change is NOT evidence of
same-rectangle DPI drift. Exit codes: `0` tested operation PASS, `1` actual
failure, `2` bad invocation, `3` missing environment/evidence/NOT_EXECUTED.

A screenshot or hardware report showing two actually connected physical monitors,
their distinct Windows scaling settings and matching IDs is needed to establish
*physical hardware* as opposed to remote desktop/virtual screens. Also record:
process architecture, Windows build, GPU, monitors and scaling, stdout and exit
code, branch+Git SHA, SDK version and whether the change happened before or
between callbacks. `probe` PASS is still **not** full HOST-03: callbacks are
purely in-memory and cannot by themselves prove real OS input coordinates.
The host application must separately demonstrate its trusted
physical-coordinate producer (no logical-to-physical confusion).

This tool is deliberately excluded from automatic Linux/Windows CI invocation;
only the portable compilation/static checks and injected regression tests run
on CI. It does not auto-configure user monitor scaling or control user devices.

## Trusted OS coordinate source — HOST-03 final evidence extension

`WindowsPhysicalCursor.Capture(snapshot)` reads **GetPhysicalCursorPos** from
Windows, never the DPI-virtualized `GetCursorPos`. It validates the sampled
signed (x,y) against a real per-monitor-DPI-aware physical snapshot *before
and after* the OS query. It rejects monitor gaps, missing native API, monitor
changes, and failures. The returned `WindowsPhysicalCursorSample` has no public
numeric constructor; it is bound to the exact `PhysicalMonitorLayout` instance.
A host may call `MoveAsync(sample, token)`, `MouseClickAsync(sample, token)` or
`PixelAsync(sample, token)`, but these overloads first reject any sample from
another desktop snapshot, then the existing callback boundary revalidates DPI,
layout and cancellation before and between external calls. No input is sent
by the source API itself. Raw `(int, int)` overloads remain for explicitly
host-proven physical inputs; the library cannot verify arbitrary external data.

Example (read-only application-owned host, never connect real input handlers
while running this sample):

```csharp
var desktop = WindowsPhysicalDesktop.CaptureSnapshot();
var sample = WindowsPhysicalCursor.Capture(desktop);
var host = new MacroExtEventHost(desktop.Layout);
host.OnMouseMove += (x, y) => Console.WriteLine($"MOCK:{x},{y}");
await host.MoveAsync(sample, CancellationToken.None);
```

The native owner test now prints `HOST03_REAL_PHYSICAL_CURSOR_SAMPLE=` and
`HOST03_REAL_CURSOR_TO_MOCK_HOST_PASS`; watch mode rejects a stale physical
sample and refuses new samples from the old snapshot after an observed scale
change. Neither mode moves the real cursor nor clicks or draws on the desktop.
A previous field log that does not contain these additional tags is valid for
its own older SHA, but is **NOT** evidence for these new checks. Full native
proof requires a fresh exact-SHA run; deterministic tests alone do not establish
real cursor provenance.

## Strict OS-sourced cursor mode (RUN000105 — requires native validation)

For an application that cannot prove whether its numeric screen coordinates were
measured in physical or DPI-logical units, opt into
`MacroExtEventHost.CreateStrictCursorHost(WindowsPhysicalDesktop.CaptureSnapshot())` instead of the
legacy `new MacroExtEventHost(snapshot.Layout)` constructor. A strict host
**rejects all untyped numeric** `MoveAsync`, `MouseClickAsync`, `PixelAsync` and
`ScrollAsync` calls before external callbacks, even if the numeric values happen
to lie inside the monitor rectangle. The public OS-origin factory
`WindowsPhysicalCursor.Capture(snapshot)` returns the only accepted typed
`WindowsPhysicalCursorSample`; use the same captured snapshot with the strict
host. The typed `MoveAsync`, `MouseClickAsync`, `PixelAsync`, and
`ScrollAsync(sample, delta, token)` overloads use rechecked DPI provenance and
exclusive input callback admission. No OS events are emitted by this library
until a consuming application installs real callbacks.

Because the MiniMacro2 language currently carries only numeric coordinates,
strict hosts do not advertise `mouse` or `screen` capabilities to runtime
scripts: compilation is unchanged, but execution preflight rejects any
script requiring raw coordinate commands **before even a preceding log**.
Use the ordinary layout constructor to retain backward-compatible numeric
script semantics only when the owner can independently guarantee input units.
Do not mistake `ScreenCoordinateUnits.PhysicalPixels` on an application-created
layout for proof that a third-party coordinate source is physical.

Positive mock evidence must show five strict-host callbacks per sampled point
(move, move+click, wheel, pixel), and negative evidence must prove that raw
integers, foreign snapshots, cancelled samples, and stale DPI topology produce
zero input effects. The read-only Windows field harness logs
`HOST03_STRICT_CURSOR_ORIGIN_PASS` for trusted samples and refuses unrelated
raw coordinates. An unexecuted harness or successful static check **does not**
complete HOST-03; exact-SHA Windows native evidence is required.

## Cancellation-aware native cursor sampling (post-RUN000105)

`WindowsPhysicalCursor.Capture(snapshot, CancellationToken)` provides an
optional cancellation-aware public overload. It rejects pre-cancelled calls
without a native cursor query, and rejects a token cancelled during the
synchronous Win32 query before producing a usable sample. The call cannot
interrupt the native OS function itself; the post-query cancellation and DPI
identity checks are the contract. Existing `Capture(snapshot)` remains supported.
The owner hardware `probe` verifies pre-cancelled read rejection with no mock
callback. Deterministic source-injection Smoke tests additionally simulate
cancellation *inside* the native-query boundary. Neither test injects input.

## Host-bound physical cursor command pack (RUN000107, native validation pending)

An opt-in language bridge avoids numerical coordinate ambiguity altogether:

```csharp
var snapshot = WindowsPhysicalDesktop.CaptureSnapshot();
var host = MacroExtEventHost.CreateStrictCursorHost(snapshot);
var registry = new CommandRegistry();
PhysicalCursorCommands.Register(registry); // no host instance captured
// Attach authorized event handlers to host; then compile and run against THIS host.
```

```text
cursormove
cursorclick
cursorscroll 120
local color = cursorpixel()
log color
```

Commands require the separate host capabilities `physicalcursor.move`,
`physicalcursor.click`, `physicalcursor.scroll`, `physicalcursor.pixel`. Their
preflight checks require `IPhysicalCursorActions` and the relevant callback;
`cursorclick` additionally requires cleanup. The host samples the native
cursor with `GetPhysicalCursorPos` **at each invocation**, validates the
captured monitor/DPI identity and accepts only typed cursor samples. No script
can inject a raw `(x, y)` through this command pack. It does **not** grant
permissions to OS input APIs itself; a host application controls what its
callbacks actually do. In tests, every callback is in-memory only.

`AutomationProvider.Register` remains separate and unchanged. Registering both
packs does **not** permit older `click 40,60`, `move 40,60`, or `pixel(40,60)`
in strict mode: capability preflight rejects the entire script, even if a
previous line would have logged a message. Register only the packs explicitly
authorized by the owning application. Cancellation, input recovery and host
shutdown are shared with the existing Automation adapter.

The deterministic Smoke suite covers typed commands with multiple hosts,
negative screen origins, gaps, stale DPI during sampling, cancellation, native
capture failure, capability denial before external effects, and uncertain
click recovery. These tests do not establish native Windows readiness until
executed for the **exact published GitHub commit**.

## Post-callback DPI identity and truthful outcomes (post-RUN000107)

An authorized external callback can itself trigger a monitor-layout or DPI change.
For all bounded physical mouse operations (`move`, `click`, `wheel`, `pixel`),
the adapter checks native DPI/topology **again after** the callback, not only
before entering it. For `pixel`, the returned color is discarded if its
monitor snapshot became stale during the query. When cancellation is also
requested, cancellation takes precedence over the post-callback drift error.
When a click callback has returned normally, its pending-button recovery
journal is cleared before post-callback validation; the callback already
returned and the host must not fabricate an additional held-button state.

This check is **detection, not rollback**: an OS or host callback may already
have made an external effect before the postcondition fails. Strict mode
continues to refuse untrusted raw coordinates and to prevent subsequent script
steps once the failed action is reported. The deterministic headless suite
injects DPI drift from move, click, scroll and pixel callbacks; it also tests
simultaneous cancellation without touching real user input. Those tests require
execution on the exact build before they count as acceptance evidence.

## Physical input quarantine after uncertain click (RUN000109)

A legacy `OnSendMouseKey("left", "click")` callback may have pressed a
physical button before throwing or returning under cancellation. The host
conservatively records pending left-button recovery. Until `CleanupAsync`
actually succeeds, **all direct physical input callbacks** (keyboard, text,
mouse move, mouse wheel, another click) are refused with `Mouse click recovery
required`, even if an application bypasses macro-session admission. Pure
pixel observation is read-only and remains available. This fail-closed check
is made under the same input lock as the held-button journal; cancelled
execution tokens do not suppress compensating mouse-up. Cleanup retries preserve
uncertain ownership and do not double-release after success. Headless mock
positive/negative regression tests cover the quarantine and resumption.

These checks cannot prove that an external callback actually released a real
physical button: the host application must supply a correctly implemented
callback and preserve its own native input lifecycle. No OS input is issued by
these tests. HOST-03 still requires physical exact-tree Windows validation.

## Uncertain keyboard injection quarantine (RUN000110)

An external `OnSendKeyboardKey` subscriber may throw after injecting only part
of a keyboard chord. The host retains its held-key journal and marks a
**sticky keyboard recovery requirement** for failed/cancelled `press`, `down`,
or `up` callbacks. From then until host-owned `CleanupAsync` has completed
the required releases, *all* new direct physical input (keyboard, typing,
mouse move, scroll, click) is rejected before callback dispatch, including
callers that bypass session admission. The cleanup path ignores the cancelled
execution token and retries failed releases without discarding journal state.

A successful deliberate `keydown` is not an uncertainty: the normal
`keydown` → other actions → `keyup` chord semantics remain available. A
rejected unowned `keyup` does not create a false recovery requirement.
Read-only pixel inspection remains possible while recovering. The host does
not assert real OS key state from mock results; the embedding application
remains responsible for correct native injection/release callbacks.


## Read-only host recovery observations and truthful capabilities (post-RUN000110)

`MacroExtEventHost.InputRecoverySnapshot` returns an immutable observational
`MacroExtInputRecoverySnapshot` (not a permission or a native key-state query).
It exposes separate `MouseReleasePending`, `KeyboardRecoveryRequired`,
`HasHeldKeys`, `InputCallbackActive`, `Maintenance`, and `Shutdown` flags,
with derived `RecoveryQuarantined` and `LocalInputUnavailable`. A successfully
held modifier is *not* uncertain keyboard recovery: `HasHeldKeys` may be true
while `RecoveryQuarantined` is false, and the current session may legitimately
continue its chord. The immutable snapshot does not release, synthesize or
prove physical OS input, and cannot be passed to the host as an admission token.

The public `Capabilities` collection now stops advertising physical input
(`keyboard`, `mouse`, and the strict `physicalcursor.move/click/scroll` pack)
while native keyboard or mouse recovery is pending. Read-only `screen` /
`physicalcursor.pixel` can remain advertised while only the input journal is
quarantined. Maintenance and shutdown stop advertising those query capabilities
as well, since `EnterCallback` refuses new operations after admission closes.
Normal deliberate `keydown` + intermediate actions + `keyup` keep the current
session's input capabilities available. `CleanupAsync` restores advertisement
only on successful recovery. Concurrent state may still change after a caller
reads `Capabilities`: all actual physical operations independently recheck the
input boundary and the runtime acquires an exclusive host lease **before**
capability preflight, so this API does not replace either safety mechanism.

Mock E2E tests check failure, recovery retry, normal chord, maintenance,
shutdown, capability re-advertisement and a previously captured snapshot that
must not silently mutate. They require an exact-tree native SDK test run
before any new HOST-03 acceptance claims.

## Uncertain text callback recovery (pending exact-SHA native validation)

A host-supplied `OnTypeText` subscriber can inject some characters and/or
hold an unknown physical key before throwing or being cancelled. Unlike
`keydown`/`keyup`, there is no trustworthy sequence of known held keys to
release. `MacroExtEventHost` now conservatively journals this separately as
`InputRecoverySnapshot.TextInputRecoveryRequired`. The host rejects *all*
subsequent physical input, session admission, and the input capability list;
read-only pixel observations remain possible. The journal is installed before
entering the text callback and is removed only after a successful return with
an uncancelled token.

**Important:** ordinary cleanup cannot infer the physical keyboard state.
While uncertain text remains, `CleanupAsync` reports `Physical input cleanup
failed` and retains quarantine unless the owning application wires exactly one
`OnRecoverTypedInput` (`Func<bool>`) callback. That callback must inspect or
restore native input state under the host's device-specific contract and
return `true` **only after** confirming no key remains held. Missing, false,
throwing, or multiple recovery callbacks cannot acknowledge completion. A
cancelled macro token does not suppress an emergency cleanup attempt. Text
already inserted into another application cannot be undone by this contract.

The new mock E2E tests cover partial exceptions, cancellation after an effect,
missing/negative/multicast recovery callbacks, idempotent cleanup, read-only
queries, and normal successful typing. The owner Windows probe also uses a
hardware-derived DPI snapshot with mock-only callbacks to confirm denial and
successful cleanup; it never types or changes real input state. Native
execution and real host callback recovery semantics must still be verified
for the exact SHA before changing HOST-03 acceptance.

## Hosted Windows native ABI regression (CI, not hardware acceptance)

The separate GitHub Actions Windows runner uses the non-interactive
`dotnet run --project tools/MiniMacro2.DpiAcceptance -c Release -- ci-native`
mode. It exercises real Windows `GetDpiForWindow`/`GetPhysicalCursorPos`
monitor/cursor provenance, rejection of raw coordinates and cursor-script
capability preflight, and typed-text recovery, with **in-memory-only
callbacks**. It never changes display scale or synthesizes user input.

`HOST03_CI_WINDOWS_NATIVE_ABI_PASS` means native Windows ABI integration
worked for the runner's *available* monitors. The accompanying mandatory
`HOST03_PHYSICAL_MIXED_DPI_NOT_VERIFIED` means this result **cannot** satisfy
real dual-monitor mixed-DPI `probe/watch` requirements, even if the CI runner
happens to report more than one display. `ci-native` never runs an automatic
DPI-change watch. Real monitor evidence is a separate acceptance dimension;
no CI log, simulated display or former SHA is reclassified as owner hardware.
