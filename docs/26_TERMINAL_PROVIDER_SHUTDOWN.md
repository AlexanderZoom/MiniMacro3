# Terminal provider and physical-host shutdown

`CommandRegistry.ShutdownAsync()` permanently prevents new macro sessions and
catalog mutations, wakes all queued registry admission requests, and completes
only when active sessions and their cleanup leases have drained. It **does not**
cancel running macros. For cooperative cancellation use
`ShutdownAndCancelAsync()`, which requests cancellation of all currently running
sessions and waits for their callbacks and cleanup. A callback that ignores
cancellation is not forcibly unloaded.

A cancellation token on either shutdown method cancels the **caller's wait**;
it never reopens admission. A subsequent `ShutdownAsync()` is idempotent and
can be awaited again. `ActivitySnapshot().IsShutdown` is an observation, not a
permission to unload an in-progress provider: wait for shutdown completion.
New runs fail before callbacks with `MM2-E-REGISTRY-SHUTDOWN`.

`MacroExtEventHost.ShutdownAsync()` performs the corresponding physical host
shutdown. It drains active session leases, **direct** callback invocations,
including asynchronous `OnWaitAsync`, and in-flight keyboard/mouse operations.
An uncertainly held key or mouse button prevents a successful shutdown. While
the host is terminally closed but not finalized, the owner may call
`CleanupAsync(CancellationToken.None)` to release pending input, then retry
`ShutdownAsync()`; cancelled macro tokens must not be used for cleanup.
Once the shutdown completes successfully, even `CleanupAsync` refuses new
callbacks: the owning application may unload its event providers.

For a hot replacement rather than permanent disposal, use
`MacroExtProviderUpdate.BeginAsync` / `BeginAndCancelAsync`. These are
**temporary** maintenance windows; do not use terminal shutdown if the host
must resume executions. Core retains no dependency on Automation or FastFingers.

All tests use synthetic callbacks only, with no physical OS input. `ProviderShutdownTests`
and `CoreConsumerRegistryShutdownChecks` cover termination, queued admission,
cooperative cancellation, canceled waits, maintenance interference, callback
drain and physical input recovery. These scenarios must be **executed** under
.NET to count as acceptance evidence; authoring them alone is not PASS.

For an application that owns **both** objects, prefer
`MacroExtProviderShutdown.ShutdownAsync(registry, host)` or
`ShutdownAndCancelAsync(registry, host)`. They close both admission gates
without waiting between closures, then await both quiescence conditions. A
failed physical cleanup never counts as successful unload. The caller still
owns the plugin DLL and may only release it after successful completion.

## Terminal recovery when physical cleanup was uncertain

A registry reporting `ActivitySnapshot().UnsafeCleanup` **must not** be
unloaded just because its session count has reached zero. Both
`CommandRegistry.ShutdownAsync()` and `ShutdownAndCancelAsync()` now close
admission immediately and drain outstanding work, then throw the public
`HostRecoveryRequiredException` when the cleanup latch is set. A terminal
failure is *not* permission to release provider callback delegates or a DLL.
A retry without verified recovery fails again; no new sessions can enter.

The owning host must first verify and complete physical recovery outside
Core (including keyboard/mouse ownership and any failed native lease). After
all registry sessions and queued admission attempts have drained, and after
any catalog maintenance lease is disposed, the host may explicitly call:

```csharp
registry.AcknowledgeTerminalCleanupRecovery();
await registry.ShutdownAsync(); // certify terminal state without reopening admission
```

This is a **terminal-only** acknowledgement. Calling it on a live registry,
while a session or maintenance window exists, or without a pending latch
throws. The existing `AcknowledgeCleanupRecovery()` is for a live, reusable
registry and intentionally refuses a registry already in terminal shutdown.
No acknowledgement ever unsets `IsShutdown`, changes a catalog revision,
or makes an old compiled macro runnable again. If the host cannot physically
verify recovery, **do not acknowledge**: leave the provider quarantined.

`MacroExtProviderShutdown` propagates the same failure from Core even if the
physical MacroExt host itself is already clean, so successful physical drain
alone never authorizes unloading the shared provider. Tests
`TerminalQuarantineTests` and `CoreConsumerTerminalQuarantineChecks` exercise
this boundary with fake failing cleanup and lease release, late failures,
shutdown cancellation, and post-recovery admission denial. Native PASS must
still be established by a real .NET execution.

## Exclusive maintenance is part of the unload drain (RUN000070 source)

A successful terminal shutdown is **not** certified by zero active macros
when either the registry or physical host still holds an exclusive update
lease. An update can continue enumerating or committing providers even when
its session count is zero. Both shutdown gates therefore wait for the
maintenance lease to be disposed, including any in-flight transaction guarded
by its operation lock. Closing a gate immediately rejects new operations;
the closing caller must still await the drain. This applies to
`ShutdownAndCancelAsync`, concurrent shutdown callers and cancelled observers.

For a coordinated `MacroExtProviderUpdate`, the owning application must finish
its update callback and dispose the update lease before awaiting the terminal
shutdown to completion. Never wait for shutdown *inside* that lease: both
parties would wait on one another. A cancelled shutdown observer does not
reopen the host or turn its active lease into a safe unload permission.

The host must independently confirm physical input recovery before invoking
`AcknowledgeCleanupRecovery` on a live registry. An outstanding admission
waiter is part of the unsafe transition and prevents that acknowledgment.
The public `Snapshot()`/`ActivitySnapshot()` properties are informational,
not a substitute for awaiting the terminal shutdown task.

These tests are authored for native .NET verification; successful static
checks alone do not establish that their runtime races are resolved.

## No unbounded CI hang on lifecycle regressions

The Smoke harness places a 25-second ceiling on each synthetic scenario. On a
timeout it prints `FAIL TIMEOUT` with the scenario name and exits nonzero
immediately: a potentially stuck provider callback may still be active, so
continuing unrelated tests in that process could produce misleading results.
The Linux CI script separately bounds the complete Smoke executable to four
minutes and the independent CoreConsumer to two minutes. These safeguards
limit wasted shared GitHub Actions minutes; they are not substitutes for real
.NET execution or permission to mark a timed-out test as passed.

`TerminalQuarantineTests` explicitly starts terminal shutdown as an outstanding
task while holding its maintenance lease, checks that recovery is denied, then
disposes the lease *before* awaiting shutdown completion. This prevents an
artificial self-deadlock introduced by the strengthened RUN000070 contract.

## Cancellation precedence for shared drain observers (RUN000075 source)

Core uses the same cancellation-aware waiting policy for registry and physical
host quiescence. If an observer supplies an already-cancelled token, that call
returns cancellation **even when all leases have already drained**. This does
not roll back terminal shutdown: later uncancelled observers may await the same
shared drain, and newly submitted scripts still fail before host effects.

The same rule applies when an observer cancels while an exclusive maintenance
lease is waiting to drain: cancellation relinquishes only the attempted
maintenance lease. It never force-disposes live sessions, unregisters a plugin
or permits unloading a live callback. If shutdown has already begun, the
maintenance cleanup cannot reopen either gate. Distinguish *observer cancelled*
from *host stopped safely*; only an uncancelled successful drain plus physical
resource recovery certifies unload.

`DrainCancellationConsistencyTests` and `CoreConsumerDrainCancellationChecks`
exercise already-drained tasks, concurrent observers, canceled maintenance,
repeated shutdown and a Core-only script denied after cancellation. These are
source-authored tests until an actual .NET build/Smoke/CoreConsumer execution
confirms PASS for the corresponding Git SHA.

## MacroExt callback-drain observer cancellation (RUN000082 source)

The physical `MacroExtEventHost` has **three independently drained resources**:
its session admission leases, direct callback invocations (including
`OnWaitAsync` returning a pending task), and in-flight keyboard/mouse input.
A caller requesting maintenance or terminal shutdown may cancel *its own*
wait without interrupting an outstanding host callback. The physical host
remains terminal after `ShutdownAsync` cancellation; a temporary maintenance
window instead closes on cancellation, but the old callback still runs until
it completes. Neither state is permission to unload a callback or DLL.

When cancellation races an already-completed callback drain, cancellation
**wins** for that observer. The owner must await an uncancelled drain again
if it needs a positive unload certificate. This matches the existing Core
registry/host admission gate contract without introducing Automation into Core.
`MacroExtQuiescenceObserverTests` covers asynchronous wait callbacks, live
input operations, independent hosts, parallel terminal observers and
coordinated registry+host shutdown; `CoreConsumerHostDrainObserverChecks`
covers the corresponding public Core host gate without Automation. Both
remain `NOT_EXECUTED` until run with an actual .NET SDK.
