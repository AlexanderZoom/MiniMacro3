# MacroExt headless host: bounded FIFO admission and physical input recovery

**RUN000064 — source implementation; .NET build and runtime tests NOT_EXECUTED until a native SDK/CI verifies this exact SHA.**

`MacroExtEventHost` now implements the public Core-only
`IAsyncExecutionSessionLease` contract in addition to `IExecutionSessionLease`.
The adapter remains an optional component of `MiniMacro2.Automation`: Core does
not reference the adapter, FastFingers, WinForms, WPF, or any physical input API.

## Owner setup and compatibility

```csharp
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

var registry = new CommandRegistry();
AutomationProvider.RegisterAll(registry);
var host = new MacroExtEventHost(maxPendingSessions: 32);
// Subscribe synthetic or application-owned MacroExt events before executing.
// Compile .mm2 source with MacroCompiler and registry, then:
// var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
//     new MacroExecutionOptions {
//         WaitForHostCapacity = true,
//         MaxHostAdmissionWait = TimeSpan.FromSeconds(3)
//     }, cancellationToken);
```

The parameterless constructor and `RunAsync` keep the original immediate
fail-fast admission behavior. `RunWithOptionsAsync` waits only when the caller
explicitly enables `WaitForHostCapacity`. The adapter allows **one active
physical input session**, with a bounded FIFO queue (`1..4096` waiters;
parameterless constructor defaults to 256). A full queue returns null and
produces `MM2-E-HOST-BUSY`. Cancellation removes a pending waiter; a host-only
admission deadline produces `MM2-E-HOST-ADMISSION-TIMEOUT`. Neither condition
performs input callbacks or counts as successful execution.

`AdmissionSnapshot` exposes read-only active/pending/limit/refusal counters.
These are **observations**, not authority to unload a plugin or proof that
physical input was released. Do not use them as a permission check. Two
independent hosts have independent queues; sharing one host across registries
intentionally shares its single physical input slot.

## Cleanup and quarantine

The runtime retains the host lease through `IExecutionCleanup.CleanupAsync`.
Only after held keyboard keys and uncertain mouse clicks have been released
is the lease disposed and the next FIFO waiter allowed to run. If a callback
partially injects input and cleanup fails, the adapter keeps its held-input
journal; new immediate or queued admissions are refused until the owner
successfully retries `CleanupAsync(CancellationToken.None)` and has addressed
any registry-level unsafe-cleanup quarantine.

A direct `TypeAsync`/mouse/keyboard call made outside a runtime-owned lease is
supported for legacy host integrations, but the adapter refuses new leases
while its physical-input callback or cleanup is in progress. **Do not** use
the async queue as a substitute for the owning application's plugin lifecycle,
permission policy, or provider maintenance. Do not unload callbacks while a
script holds a lease; use `CommandRegistry` provider maintenance/cancellation
and await session drain before unloading. No untrusted DLL sandbox is claimed.

## Verification evidence

`MacroExtAsyncAdmissionTests` contains 14 headless scenarios: constructor
bounds and ABI, immediate refusal, FIFO/anti-bypass/full queue, cancelled and
pre-cancelled waiters, held-key and mouse-click recovery, reentrant input,
opt-in runtime E2E, legacy runtime behavior, cancellation, timeout, cleanup
ordering, and independent host isolation. They are authored but **not PASS**
until native .NET build/Smoke/CoreConsumer/CLI complete for the exact tree.
