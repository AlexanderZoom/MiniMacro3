# MacroExt-shaped event bridge (RUN000026 source; native verification pending)

`MiniMacro2.Automation.MacroExtEventHost` is an **optional standalone adapter**
for host applications that already expose callbacks resembling legacy
`MiniMacro.MacroExt`. It is not the legacy assembly, does not load FastFingers,
and has no WinForms/WPF/Windows dependencies. Core does not reference this type.

## Wiring and execution

```csharp
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

var host = new MacroExtEventHost();
host.OnSendKeyboardKey += (keys, action) =>
    Console.WriteLine($"Keyboard: {string.Join("+", keys)} / {action}");
host.OnTypeText += text => Console.WriteLine($"Text: {text}");
host.OnTestOut += message => Console.WriteLine(message);

var registry = new CommandRegistry();
AutomationProvider.RegisterAll(registry);
var compilation = new MacroCompiler().Compile("key \"Ctrl+S\"\nlog \"done\"\n", registry);
if (!compilation.Success) throw new InvalidOperationException("Invalid script");
var result = await new MacroRuntime().RunAsync(compilation.Program!, registry, host);
if (result.Status != MacroRunStatus.Completed)
    throw new InvalidOperationException(result.ErrorCode);
```

**The example is authored source, not a native-tested release.** The owning
application is responsible for real key mapping, OS permissions, event handler
lifetime, and physical device safety. Wire only trusted handlers. Core is not
an isolation sandbox for untrusted event subscribers.

## Legacy event mapping

| MacroExt-shaped event | Automation action or function |
| --- | --- |
| `OnSendKeyboardKey(string[] keys, string action)` | `key` (`press`), `keydown` (`down`), `keyup` (`up`); `Ctrl+S` splits into two keys |
| `OnMouseMove(int x, int y)` + `OnSendMouseKey(string key, string action)` | `click x, y` moves then sends `left/click` |
| `OnMouseMove` | `move` |
| `OnMouseWheel(int delta, bool horizontal)` | `scroll` uses `horizontal=false` |
| `OnTypeText(string text)` | `type` |
| `OnGetPixel(int x, int y)` | `pixel(x,y)`; portable strict `#RRGGBB` string instead of `System.Drawing.Color` |
| `OnScreenRuleExecute` / `OnScreenRuleResult` | `sr_execute` / `sr_result` |
| `OnTestOut(string text)` | Core `log` |
| `OnCheckKeyboardKey` / `OnCheckMouseKey` | Public adapter query methods (not language keywords) |

New host-only extension events `OnReadOcr`, `OnRuleState`, and
`OnWindowActive` provide the remaining Automation functions. They are **not**
claimed to exist in the historical MacroExt. `OnWaitAsync` optionally replaces
`Task.Delay` for deterministic mock tests; the handler must honor cancellation.

`AutomationProvider.RegisterAll(registry)` installs all 13 Automation descriptors
without capturing any registration-time host. The original
`Register(registry, service)` remains available for hosts that deliberately
select optional command groups based on a service interface.

The adapter advertises capabilities only when a complete corresponding group
is wired: `keyboard` requires keyboard+type callbacks; `mouse` requires move,
click and wheel; `screenrule` requires state, execute and result callbacks.
`screen`, `windows`, and `ocr` each require their corresponding handler.
This conservative grouping may require wiring unused handlers. It prevents
silently returning success for missing legacy event handlers. If callbacks are
removed after preflight, the affected command faults rather than pretending to
have executed. Callback exceptions become redacted `MM2-E-HOST` diagnostics.

## Cancellation, cleanup, concurrency

Each adapter tracks keys pressed by `keydown` and releases them with `up`
events in `IExecutionCleanup.CleanupAsync`, including when a subscriber fails
or the script is cancelled. Cleanup tries each held key even if one release
fails; a failed release is reported as `MM2-E-CLEANUP`. No cancelled execution
token is passed to cleanup. The adapter cannot guarantee physical release if
an application callback itself fails, and synchronous callbacks must not block
indefinitely.

**Create a separate adapter instance per concurrent macro session.** The
legacy event protocol does not carry a run/session identifier, so sharing one
adapter across concurrent runs cannot safely attribute held keys. The host
must coordinate subscriber removal with cancellation and completion; registry
unload/replacement is refused while a session is active.

`tests/MiniMacro2.Smoke/MacroExtEventAdapterTests.cs` contains authored
positive and negative mock E2E checks for event order, arguments, capabilities,
cancellation, fault redaction, cleanup, and session isolation. They remain
`NOT_EXECUTED` until compiled and run by a real .NET SDK on the exact commit.

## Exclusive execution sessions and uncertain input state (source: RUN000027)

`MacroExtEventHost` implements the optional Core contract
`IExecutionSessionLease`. `MacroRuntime` acquires this lease **before** querying
capabilities or calling the host and retains it through cleanup. A concurrent
attempt using the **same host instance** is rejected without host effects:
`Faulted / MM2-E-HOST-BUSY`. Distinct instances can run independently.
After the first run has finished cleanup, the same instance may be reused.

If releasing a held key fails, the adapter retains its uncertain key state and
refuses further sessions with `MM2-E-HOST-BUSY`. The application must repair the
handler and explicitly retry `await host.CleanupAsync(CancellationToken.None)`;
only successful release clears the quarantine. Do not ignore `MM2-E-CLEANUP`.

`IExecutionSessionLease` is optional: existing Core hosts that do not implement
it remain compatible. Host authors managing exclusive resources can implement
`IDisposable? TryAcquireSession()`; return `null` when occupied and ensure that
`Dispose()` releases the reservation. No physical input should occur during
acquisition. Exceptions are redacted as `MM2-E-HOST-LEASE` and cannot be treated
as successful execution. The lease is not a substitute for cooperative
cancellation or for a host's own resource cleanup implementation.

All corresponding smoke, negative, concurrency and Core-only consumer tests are
authored but remain **NOT_EXECUTED** until native .NET validation on this SHA.

## Keyboard safety extension (RUN000059)

The event bridge validates a conservative canonical key vocabulary and tracks held keys
in acquisition order. Cleanup releases in reverse order, including after partial
press callbacks or failed key-up handlers. See `26_MACROEXT_KEYBOARD_SAFETY.md`
for exact accepted names, host obligations and negative E2E cases.

## Return-valued event ownership (RUN000063, native validation pending)

The standalone adapter rejects **multiple subscribers** to any value-returning
`Func` event: `OnGetPixel`, `OnReadOcr`, `OnWindowActive`, `OnRuleState`,
`OnScreenRuleResult`, `OnCheckKeyboardKey`, and `OnCheckMouseKey`.
A .NET multicast `Func` would otherwise invoke every subscriber and silently
return only the last value. For the first five events, ambiguous registration
removes the corresponding runtime capability from the immutable capability
snapshot; the runtime's entry preflight then rejects the macro before any
script action. Direct state queries reject ambiguity before invoking either
subscriber. Unsubscribing back to one handler restores availability.

`OnWaitAsync` likewise requires exactly one subscriber when supplied. A multicast
`Func<TimeSpan,CancellationToken,Task>` could start an earlier task and discard
its handle. Ambiguous callbacks and null tasks now fail as a controlled host-wait
fault; no asynchronous wait callback is invoked on ambiguity. When absent, the
adapter continues to use cancellable `Task.Delay`. When exactly one handler is
present, the normal callback contract is unchanged. Action-only events remain
multicast and preserve invocation order; `OnSendKeyboardKey` still isolates
mutable `string[]` arguments per subscriber.

These rules concern the **standalone bridge**, not historical behavior of the
original MacroExt assembly. Tests are source-authored in
`MacroExtReturnEventSafetyTests.cs`; they must pass native .NET execution before
being credited to acceptance.


## Optional host FIFO admission (RUN000064 source)

`MacroExtEventHost` implements `IAsyncExecutionSessionLease` and can opt in to
cooperative host-scoped FIFO queuing through `WaitForHostCapacity`. The default
`RunAsync` remains fail-fast. See `27_MACROEXT_ASYNC_HOST_ADMISSION.md` for
limits, cancellation, cleanup ordering, and native verification status.

## Partial text callback safety (pending native verification)

`OnTypeText` is external code and may insert only part of the requested string
before throwing or observing cancellation. Such an error now triggers a
persistent `TextInputRecoveryRequired` journal. New physical input and runtime
session admission are denied until a host-owned recovery callback confirms
that no physical keys remain held. A normal successful type operation does
not change the recovery journal.

The optional `OnRecoverTypedInput` event is a single `Func<bool>` subscriber,
not a language command or an automatic Win32 reset. Return true only after
native device cleanup/verification. An absent, false, throwing or multicast
subscriber leaves `CleanupAsync` failing and the host quarantined. The
application may retry cleanup after it repairs its native keyboard state.
The library cannot reverse characters already inserted by the callback and
does not pretend a mock callback proves physical Windows input was released.
