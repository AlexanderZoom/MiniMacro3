# MacroExt event keyboard safety — RUN000059 implementation contract

The **standalone** `MiniMacro2.Automation.MacroExtEventHost` provides a conservative
key-name validator for its `key`, `keydown` and `keyup` actions. The validator is
specific to this event adapter; it is not a language keyword table and does not
restrict independently implemented `IAutomationActions` hosts.

Accepted **case-sensitive** key names:

- `A`–`Z`, `0`–`9`, `F1`–`F24`, `Numpad0`–`Numpad9`.
- `Enter`, `Escape`, `Tab`, `Space`, `Backspace`, `Delete`, `Insert`,
  `Home`, `End`, `PageUp`, `PageDown`, `Up`, `Down`, `Left`, `Right`,
  `CapsLock`, `NumLock`, `ScrollLock`, `PrintScreen`, `Pause`.
- `OemPlus`, `OemMinus`, `OemComma`, `OemPeriod`, `NumpadAdd`,
  `NumpadSubtract`, `NumpadMultiply`, `NumpadDivide`, `NumpadDecimal`,
  `NumpadEnter`.
- Modifier names: `Ctrl`, `Shift`, `Alt`, `Win`.

A chord is a single key, a modifier, a sequence of distinct modifiers, or
modifiers followed by **one** non-modifier key. Examples: `Ctrl+S`,
`Ctrl+Shift+S`, `Ctrl+Shift` (for holding both modifiers). Duplicated keys,
unknown names, empty components, a non-modifier before the last component,
and more than five components are rejected **before** a keyboard callback.
The adapter also rejects chord strings longer than 64 characters before splitting
components, avoiding large temporary allocations from hostile input.
There is no silent translation of unknown names into random native key codes.

The bridge passes a validated `string[]` to the original
`OnSendKeyboardKey(keys, action)` event. `press` remains one callback, so the
subscribing host must perform the actual key mapping and press/release sequence.
The bridge records potentially held keys **before** dispatch. If the callback
throws or cancellation interrupts it, runtime cleanup attempts individual
`up` events in reverse acquisition order. Successful `press` callbacks remove
only the temporary holds they introduced; they do not erase a previous
`keydown` hold on the same key. Explicit successful `keyup` removes a hold.
A failed or cancelled `keyup` retains the hold for cleanup retry.
`keyup` may release **only** keys tracked as held by this bridge; a chord
containing any unowned key is rejected atomically before the host callback.
To release unrelated physical keys, the application must use its own explicit
input-recovery facility rather than a macro claiming ownership of them.

Keyboard callbacks and cleanup are mutually exclusive. A nested or concurrent
keyboard operation is rejected rather than running during an in-progress host
callback; callbacks are never invoked while holding the bridge state lock.
New session admission is also denied while a keyboard callback is active.
`CleanupAsync` tries every held key even after one release fails; failed
releases remain tracked. `TryAcquireSession` denies new sessions while any
potentially held key remains. The host owner must resolve the actual physical
input state before retrying cleanup or allowing further execution. No API can
guarantee physical key release if the host's own callback does not cooperate.
The host callback exception message is not included in the public runtime
error. This bridge has no direct Windows input, UI, or FastFingers dependency.

New positive/negative E2E test source is
`tests/MiniMacro2.Smoke/MacroExtKeyboardSafetyTests.cs`, registered by
`Program.cs`. Tests cover canonical and malformed chords, reverse release,
re-acquisition, duplicate holds, callback failures, cancellation, failed
release retry, and explicit cleanup recovery. RUN000060 adds regression
source for unowned release, atomic chords, cancellation during `keyup`,
reentrant callback/cleanup exclusion, admission while a callback is active,
bounded chord parsing and partial cleanup recovery. **These tests are
NOT_EXECUTED until a real .NET SDK run reports their results.**

## RUN000061 — shared physical-input boundary and untrusted callback arrays

All physical input callbacks (`key`, `keydown`, `keyup`, `type`, `click`,
`move`, `scroll`) now share the same non-reentrant input gate as keyboard
cleanup. A callback may synchronously query other host services, but cannot
start another physical input action or cleanup before returning. A mouse click
holds the gate across both movement and button dispatch; cancellation is still
checked between those two effects. New execution sessions cannot be admitted
while any physical input callback is active. This is an explicit **rejection**
policy, not an implicit queue or a promise to interrupt non-cooperative native
callbacks. Exceptions always release the gate; the held-key journal remains
conservative when a callback may have partially injected keyboard input.

`OnSendKeyboardKey` is a multicast event whose subscribers are external host
code. Each subscriber now receives a separate copy of the validated key array
for `press`, `down`, `up` and cleanup. A subscriber changing its argument cannot
rewrite the bridge's held-key journal, remove another key's ownership, or
change the key names delivered to subsequent subscribers. As with ordinary
.NET multicast events, an exception stops further subscriber dispatch and
triggers the existing cleanup path where applicable. No physical key release
is claimed unless the host callback actually succeeds.

Seventeen positive/negative mock-host checks exercise subscriber mutation,
release ownership, cleanup order, keyboard/text/mouse reentrancy, new-session
admission and gate recovery after callback failure. These are authored tests,
**not native PASS evidence** until run with a .NET SDK.

## RUN000062 — conservative mouse click recovery (source-authored; native verification pending)

The same standalone MacroExt event host now tracks **potentially incomplete left-button
clicks**. The bridge first moves the cursor; only after that callback returns and
cancellation is checked does it mark the left button as potentially held and
invoke `OnSendMouseKey("left", "click")`. A normally completed, non-cancelled
click clears the pending journal. A throwing or cancelled click retains the
journal because the external callback may have sent mouse-down before failing.

Runtime cleanup (with an uncancelled recovery context) then attempts
`OnSendMouseKey("left", "up")` exactly once per pending click. It also attempts
**every** held keyboard release even when mouse recovery fails. A failed mouse
release keeps the journal pending, makes runtime return `MM2-E-CLEANUP`, and
blocks `TryAcquireSession` until an explicit successful `CleanupAsync` retry.
No pending button is recorded if the move callback fails or cancellation occurs
before the click callback. A completed click is never given an extra `up`.
The bridge never claims to know whether a native callback actually injected
mouse-down: this is conservative recovery for the one click that the macro
attempted, not a general-purpose facility for releasing unrelated mouse buttons.

**Host contract:** subscribers implementing `OnSendMouseKey` must support
`("left", "up")` as an idempotent recovery operation. The bridge cannot
prove physical release if the subscriber fails, ignores the operation, or
mutates physical input outside its control. Host owners must not start another
macro while recovery remains pending. `CleanupAsync` intentionally ignores a
cancelled execution token to prioritize releasing physical input. All input
callbacks and cleanup remain mutually exclusive. This is an Automation-only
adapter behavior; the Core command language and public interfaces are unchanged.

`MacroExtMouseRecoveryTests` contributes eleven source-authored positive and
negative mock-host E2E scenarios: successful click, partially failed click,
cancellation, cleanup failure and explicit recovery, keyboard/mouse joint
cleanup, failed/cancelled move, nested cleanup rejection, recovery with a
cancelled token, missing mouse capability and no stale journal after a later
script fault. These checks are **NOT_EXECUTED** until a real .NET SDK verifies
the exact commit SHA. No native Windows input is tested.

Host integrations may inspect the read-only
`MacroExtEventHost.HasPotentiallyHeldInput` property to detect an outstanding
keyboard or mouse journal entry without exposing physical key names. This is
**only an observation**: it can be true during an ordinary active key hold and
false even if an uncooperative native handler left a device pressed. It is not
an authorization to unload a provider or bypass session admission.

A second direct `MouseClickAsync` call is also rejected **before cursor movement**
while a previous click still requires recovery; it cannot silently overwrite or
clear the pending journal. Successful explicit cleanup re-enables clicks.
