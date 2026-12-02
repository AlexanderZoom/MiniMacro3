# Cooperative provider shutdown — opt-in registry cancellation

`MiniMacro2.Core` now offers two distinct maintenance paths. Neither path loads,
unloads, or disposes plugin assemblies; the embedding host owns that operation.

- `await registry.BeginMaintenanceAsync(token)` is the original **wait-only**
  operation. It stops new execution admission but does **not** cancel active
  sessions. The host must stop them itself or allow them to complete.
- `await registry.BeginMaintenanceAndCancelAsync(token)` stops admission,
  requests cooperative cancellation of **all active sessions on this registry**,
  and waits until callbacks, host cleanup, and host session leases have finished.
  Only then does it return a `CommandCatalogMaintenance` update lease.

A cancellation requested by maintenance produces `MacroRunStatus.Cancelled`
with `MM2-E-CANCELLED`, not a time-budget failure. The deadline remains a
separate budget. A host cleanup failure still returns `MM2-E-CLEANUP`; it is
never reported as a clean cancellation. Existing `RunAsync` signatures and the
legacy `Acquire` API are preserved.

```csharp
using var maintenance = await registry.BeginMaintenanceAndCancelAsync(shutdownToken);
var oldRevision = maintenance.Snapshot().Revision;
// After all old sessions have drained, replace/remove providers atomically.
if (!maintenance.TryReplaceCatalog(oldRevision, updatedProviderExports))
    throw new InvalidOperationException("Catalog changed: retry from a fresh revision");
// Dispose the maintenance lease to reopen new-run admission.
```

**Safety contract:** cancellation is cooperative. Host callbacks must observe
`CancellationToken`, release resources in `IExecutionCleanup.CleanupAsync`, and
must not abandon outstanding physical-input operations. Core never forcibly
terminates an uncooperative callback. If cancellation fails to drain before the
host's wait token is cancelled, no unload permit is issued and the maintenance
gate reopens without changing the catalog. The caller must still wait for
remaining sessions to drain before trying ordinary provider mutation.

Cancellation callbacks are dispatched independently on the .NET thread pool,
not executed synchronously on the thread calling `BeginMaintenanceAndCancelAsync`.
This is important when a host's `CancellationToken.Register` handler blocks:
other sessions still receive cancellation, and the API returns an awaitable
Task without blocking its caller. It is **not** a guarantee that a malicious or
noncooperative handler can be forcibly stopped. A maintenance lease is issued
only after all dispatch tasks and active execution/cleanup leases have drained.
Cancelling the *maintenance wait token* can end the wait while a callback is
still blocked: the gate reopens but active sessions continue to prevent provider
mutation. The host must never interpret a cancelled wait as unload permission.
Do not share a registry with unrelated tenants; dispatch uses one thread-pool
task per active session and is intended for trusted in-process providers.

Cancellation callbacks are invoked outside the registry lock to avoid
reentrant deadlocks. If a callback throws during cancellation, Core still
waits for all sessions to drain but refuses to return an unload permit;
the exception text is redacted. The registry also latches
`ActivitySnapshot().UnsafeCleanup = true` **before** the faulting cancellation
request can release its last session lease. This applies even when the caller
has abandoned or cancelled the maintenance wait: a callback fault must never
silently reopen execution or plugin unload. Concurrent/repeated cancellation
requests are counted individually; session drain awaits the final outstanding
request rather than relying on a boolean "cancelling" flag. This is a host
integration fault, not a successful provider update. If host cleanup or host
session-lease release fails, the registry likewise records
`ActivitySnapshot().UnsafeCleanup = true` and
refuses **all provider mutation, new execution admission and maintenance permits**.
An attempted run fails before acquiring a host session or executing callbacks,
with `MacroRunStatus.Faulted` / `MM2-E-HOST-RECOVERY`; this is distinct from
catalog mismatch and maintenance-in-progress. Cancellation requested by the
caller before admission still takes precedence. Active sessions are counted as
drained only after their synchronous cancellation callbacks have finished,
not merely when a macro's final host cleanup returns. After the host
has actually recovered the physical resources and all sessions are drained,
call `registry.AcknowledgeCleanupRecovery()` explicitly to clear this latch.
Acknowledgment is never automatic and cannot occur during an active session.
It does not increment the catalog generation or replace compiled programs.
The embedding host must not call it until it has physically verified recovery;
Core cannot inspect held keys or OS resource handles.

The API cancels **all** sessions in the selected `CommandRegistry`, not only
sessions using a particular provider. For selective shutdown, the host should
use separate registries or retain its own per-run cancellation tokens. Do not
share a registry across unrelated tenants expecting isolation. A cancelled
maintenance request before admission closes has no side effects.

Tests: `MaintenanceCancellationTests` and `MaintenanceAsyncDispatchTests`
(Smoke), plus `CoreConsumerMaintenanceChecks` and
`CoreConsumerCancellationDispatchChecks` (Core-only external consumer). They are
headless and use synthetic callbacks and cleanup gates; no FastFingers or
physical input is required. Native execution is required before these tests
may be reported as PASS.

## Cancellation intent and noncooperative host admission (post-CI fix)

When `BeginMaintenanceAndCancelAsync` closes registry admission, it marks
cancellation intent on every already-active session **synchronously** while
holding the registry lock. Token callback dispatch still runs asynchronously,
so a blocked host registration cannot freeze the maintenance caller or prevent
another session from receiving its cancellation. A host that returns an
asynchronous physical lease between the intent marker and the later token
callback is rejected by the runtime before any script effect, and its lease
is disposed. The intent is not permission to unload: the registry continues
to await every session, callback and physical lease before issuing a maintenance
lease. Callback failures still quarantine the registry and produce a redacted
`cancellation callback failed` maintenance error, never an unload permit.
