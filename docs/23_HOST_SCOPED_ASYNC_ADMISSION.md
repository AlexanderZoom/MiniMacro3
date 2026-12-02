# Host-scoped FIFO admission — public Core-only contract (RUN000051)

**Status: source implementation, native .NET verification NOT_EXECUTED.**
This is an independent library API; it does not require FastFingers, Automation,
GUI, OS input, or a plugin loader.

## Why two admission layers?

`CommandRegistry` owns the upper bound on *all* live macro sessions using one
registry. A physical input host or shared remote resource may have a stricter
limit. Previously, `IExecutionSessionLease.TryAcquireSession()` immediately
returned null (`MM2-E-HOST-BUSY`) for a second run. That remains the default.

For cooperative host-scoped waiting, implement
`IAsyncExecutionSessionLease : IExecutionSessionLease` on your host:

```csharp
private readonly HostSessionAdmissionGate _gate = new HostSessionAdmissionGate(1, 32);

public IDisposable? TryAcquireSession() => _gate.TryAcquire();
public Task<IDisposable?> AcquireSessionAsync(CancellationToken token)
    => _gate.AcquireAsync(token);
```

The host still implements `IExecutionHost`, owns physical resources, and
optionally implements `IExecutionCleanup`. The gate only controls the number
of simultaneous host leases; it cannot release held keys or repair broken
callbacks. **Do not** share one gate between unrelated tenants unless their
shared capacity is intentional. Hosts can use their own implementation of
`IAsyncExecutionSessionLease` if they need a different scheduling policy.

## Runtime opt-in and backward compatibility

```csharp
var result = await new MacroRuntime().RunWithOptionsAsync(program, registry, host,
    new MacroExecutionOptions {
        WaitForHostCapacity = true,
        MaxHostAdmissionWait = TimeSpan.FromSeconds(3),
        CaptureTrace = true
    }, cancellationToken);
```

- `RunAsync` and `WaitForHostCapacity=false` retain the old immediate
  `TryAcquireSession` behavior and the old trace event sequence.
- When enabled, the host **must** implement `IAsyncExecutionSessionLease`;
  otherwise Core returns `Faulted / MM2-E-HOST-ASYNC-UNSUPPORTED` before any
  host capability query or script effect.
- A full host wait queue returns `null` and produces `MM2-E-HOST-BUSY`.
  Host gate constructors accept `1..4096` active slots and `1..4096` pending
  waiters (default 256). New immediate callers cannot steal an available slot
  from an older queued caller.
- `MaxHostAdmissionWait` is optional, must be strictly positive and no longer
  than ten minutes, and requires `WaitForHostCapacity=true`. Its expiry returns
  `Faulted / MM2-E-HOST-ADMISSION-TIMEOUT`. This timeout is independent of
  `MaxAdmissionWait` (registry queue) and `MaxDuration` (entire execution).
- Owner cancellation, cooperative provider-maintenance cancellation, and the
  overall `MaxDuration` still stop a pending host wait. No macro host callbacks
  or resource usage counters are charged for a rejected host admission.
- With `CaptureTrace=true`, host queue events are `HostAdmissionRequested`,
  `HostAdmissionGranted`, `HostAdmissionTimedOut`. They carry no script arguments,
  provider exception messages, or host payloads. They are absent by default.

**Ordering and resource cost:** Core acquires a registry session first and
then requests a host lease. A host waiter therefore occupies one registry
slot while waiting. Set the registry limit to cover the maximum intended
host waiters and live callbacks, or use separate registries. The host gate's
`Snapshot()` counters are observational and cannot authorize provider unload.

## Cancellation, cleanup, and quarantine

An async host **must** honor the provided token, remove its pending waiter,
and avoid effects until a lease is granted. The included
`HostSessionAdmissionGate` removes cancelled FIFO waiters, forwards capacity,
and makes returned leases idempotently disposable. The runtime retains the
host lease through normal macro cleanup, even on cancellation or fault.

A normal busy/null result or host-only admission timeout is not a quarantine.
A throwing lease acquisition (other than token-matched cooperative async cancellation) can have
reserved an unknown physical resource. Core latches
`ActivitySnapshot().UnsafeCleanup`, blocks all new registry admissions and
provider changes, and returns redacted `MM2-E-HOST-LEASE`. A failing host
lease disposal has the same quarantine semantics. Immediate synchronous host
acquisition exceptions always quarantine, even if the owner cancels at the
same instant; an unrelated cancellation exception cannot conceal an ambiguous
physical reservation. Only after physical recovery
and complete session drain may the owner call
`registry.AcknowledgeCleanupRecovery()`.

A host that ignores cancellation may indefinitely block its own async
callback: Core does not forcibly abandon the task, since an abandoned task
could later grant a physical lease that nobody can release. If a third-party
host returns a lease *late* despite an expired host-only deadline, Core disposes
that lease and refuses to execute script effects. Failure of that late disposal
quarantines the registry. This does not make an indefinitely stalled callback
safe or bounded: host callbacks must be cancellation-cooperative. The gate
itself is cancellation-cooperative.

## Verification matrix

- `HostAsyncAdmissionTests`: FIFO, anti-bypass, queue saturation, idempotent
  lease, per-host isolation, cancellation, parallel slots, legacy immediate
  behavior, opt-in E2E, timeout, overall deadline, maintenance cancellation,
  unsupported host, invalid options and unsafe callback quarantine.
- `CoreConsumerAsyncAdmissionChecks`: separate .NET consumer references **only
  MiniMacro2.Core**, tests actual public host API, async execution and trace.
- Existing Smoke/CoreConsumer/CLI remain regression requirements.

All cases are authored; no PASS is claimed without native execution of the
exact source SHA. No GitHub Actions minutes should be spent solely to confirm
this document or a cosmetic edit.

## Terminal host shutdown and safe drain (RUN000052 source)

A host owner preparing to dispose a physical input device or remote connection
can **irreversibly** stop future leases and await the release of every active
lease and queued request:

```csharp
await _gate.ShutdownAsync(cancellationToken);
// Now no gate-owned host lease or pending waiter remains.
// The host must still verify its own physical cleanup before disposal.
```

`ShutdownAsync` wakes **all** pending FIFO callers, which receive `null`
(the runtime reports `MM2-E-HOST-BUSY` without executing script effects),
blocks new immediate and asynchronous admissions, and completes only after
active leases and queued waiters have drained. It does not cancel a running
macro or force-release a held key; the host is responsible for stopping its
own callbacks and for safe physical cleanup. This avoids claiming a device is
safe to unload while a live macro still owns it.

A cancellation token on `ShutdownAsync` cancels **only the caller's wait**;
shutdown stays in force, and the owner can await `ShutdownAsync()` again later.
Concurrent/repeated shutdown calls are idempotent. `Snapshot().IsShutdown`
is an observational terminal-state flag, not proof that all active sessions
have drained: await the shutdown task to prove drain. To accept new sessions,
create a new host and gate after the old host is fully cleaned up. This
shutdown is separate from `CommandRegistry.BeginMaintenanceAndCancelAsync`:
provider maintenance controls registry lifecycle, while the host gate controls
host-owned resources. Do not use a host gate as a replacement for provider
maintenance or registry cleanup quarantine.

`HostAdmissionShutdownTests` and `CoreConsumerHostShutdownChecks` cover live
macro execution, queued refusal, multi-slot drain, cancellation, terminal
rejection, idempotence, independent hosts, and resource release. These tests
are source-authored until native .NET execution confirms their exact SHA.

## Noncooperative cancellation completion (RUN000053 source; native tests pending)

A third-party asynchronous host may ignore cancellation and resolve its
`AcquireSessionAsync` task *after* the owner stops, the provider maintenance
request cancels the session, or the overall run deadline passes. Provider
maintenance marks session cancellation intent before dispatching asynchronous
token callbacks, so a late host grant cannot slip through the scheduling gap. This includes
both `null` and a physical lease. Runtime must preserve the interruption
(`MM2-E-CANCELLED` or `MM2-E-TIME-BUDGET`), not misreport `MM2-E-HOST-BUSY`
or execute script effects. Any late lease is disposed before returning.
Failure to release triggers registry quarantine (`MM2-E-HOST-LEASE`);
no secret host exception message crosses the public boundary.

Host-only wait expiry remains `MM2-E-HOST-ADMISSION-TIMEOUT` when the run
itself was not interrupted. If both are signalled, owner/maintenance/overall
run cancellation wins. This does **not** make noncooperative host callbacks
finite: the host must eventually return for Core to inspect/release the lease.
Added independent CoreConsumer and Smoke positive/negative cases;
status is **NOT_EXECUTED** until native .NET runs on this exact revision.

## Reversible host maintenance (RUN000054 source; native tests pending)

The host gate also offers a **temporary**, exclusive maintenance window for a
physical device shared by several independent registries. This is distinct
from provider catalog maintenance, which controls one `CommandRegistry`, and
from terminal `ShutdownAsync()`, which can never be undone.

```csharp
using (var exclusive = await _gate.BeginMaintenanceAsync(cancellationToken))
{
    // All existing host leases and pending host admission requests have drained.
    // Host owner may safely reconfigure the physical resource. This does not
    // automatically stop callbacks or release held input keys.
}
// After disposal, new host leases may be granted unless ShutdownAsync ran.
```

- Before yielding the exclusive `HostSessionGateMaintenance` lease, the gate
  closes synchronous and asynchronous admission, wakes and rejects every
  existing FIFO waiter, and waits for **all active physical leases and those
  waiters** to finish. New requests during maintenance return `null`.
- The lease is idempotently disposable and its disposal resumes normal FIFO
  admission. A concurrent maintenance request is rejected, not given a second
  exclusive lease. `Snapshot().IsInMaintenance` is observational; only awaiting
  the exclusive lease proves the host was drained.
- If cancellation interrupts the wait *before* lease acquisition, the gate
  resumes admission and does not dispose or interrupt existing sessions. The
  host owner remains responsible for cancellation/cooperation of live macros.
- Permanent `ShutdownAsync()` supersedes the temporary pause. Releasing the
  maintenance lease after shutdown does not reopen admission. A pending
  maintenance request superseded by shutdown fails without a live lease.
- **Host owners must coordinate external resource maintenance and concurrent
  hosts:** this gate protects only leases issued by this one gate instance,
  not unmanaged users of the same device, global input events, or a plugin
  provider living on a different resource. Do not interpret an exclusive host
  lease as permission to replace a provider catalog without obtaining the
  registry's own maintenance lease.

`HostGateMaintenanceTests` tests queue drain, existing sessions, re-entry,
abort/resume, concurrent shutdown, host isolation, exact observational
`Snapshot()` maintenance/shutdown transitions, cancellation of queued waiters,
and actual .mm2 effects. A snapshot never substitutes for awaiting the
exclusive lease or terminal drain. The snapshot constructor accepts the
maintenance-state flag as a separate value; it is not inferred from shutdown.
`CoreConsumerHostMaintenanceChecks` compiles and executes a macro via an
independent Core-only .NET project using the public host API. Until actual
native .NET execution on this revision, these are authored test cases only.

## RUN000056 merged source-level maintenance ABI and FIFO cancellation hardening (native pending)

`HostSessionAdmissionSnapshot` explicitly receives both terminal shutdown and
reversible maintenance booleans from its owning gate. RUN000054
used an undeclared constructor identifier and was **not compilable**. The
canonical RUN000055 already repaired that constructor; RUN000056 preserves
that repair while adding a source-contract check and cancellation hardening. The signature and call-site source
contract are now checked by `tools/check_static.py` as a supplemental guard.
This guard **does not replace Roslyn or actual .NET tests**.

Queued admission callbacks now capture their own immutable waiter object
instead of closing over the mutable current-waiter local. New Smoke regressions
cover cancellation of the head and tail FIFO waiters, full queue limits,
maintenance state snapshots, isolation across hosts, terminal shutdown,
48 repeated cancellation/release interleavings, and rejected invalid bounds.
Independent CoreConsumer tests validate the public API without referencing
Automation/FastFingers. All native status remains NOT_EXECUTED until an SDK
actually builds and runs this exact commit.

## FIFO wake/rearm across temporary host maintenance (RUN000082 source)

A physical host FIFO waiter can be signalled while a temporary maintenance
window is closing. If that window is cancelled before the waiter resumes, the
old signal may already be completed while the physical slot remains occupied.
The gate must recheck terminal/maintenance state and slot ownership under its
lock, then **rearm a fresh task signal** before awaiting again. Otherwise a
previously signalled waiter can spin without suspension and consume CPU until
a slot is released. This invariant applies separately at the registry and
physical-host levels: the registry scheduler was corrected in RUN000081; the
physical host gate is corrected in RUN000082.

Cancellation registrations target the exact wait signal from their iteration,
not a mutable next signal. Cancelled FIFO positions are reclaimed, a surviving
successor inherits availability and no maintenance wake grants physical input
prematurely. `HostAdmissionRearmTests` covers Core FIFO and MacroExt host-level
maintenance cancellation, successor transfer and isolation of independent
physical hosts. Source-authored tests are NOT_EXECUTED until a real .NET run.
