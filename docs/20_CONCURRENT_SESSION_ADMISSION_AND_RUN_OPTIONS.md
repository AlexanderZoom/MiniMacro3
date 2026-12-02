# MiniMacro2 Core — bounded concurrent sessions and named run options

**Engineering source implementation (RUN000048).** Native .NET 8 build/Smoke/CoreConsumer/CLI proof of this exact commit is **NOT_EXECUTED** until a real SDK run. This document describes intended public API and regression coverage, not a certified release.

## Registry-owned concurrent session admission

A `CommandRegistry` is a host-owned catalog and execution lifetime boundary. It now has a default cap of **128 concurrent session leases**. A host can set a **stricter** cap, or a higher one up to **4096** when workloads require it. Invalid values throw `ArgumentOutOfRangeException` at construction.

```csharp
var registry = new CommandRegistry(maxConcurrentSessions: 16);
Console.WriteLine(registry.ConcurrentSessionLimit);
```

If all slots are occupied, the next `MacroRuntime.RunAsync` returns `Faulted` with code `MM2-E-SESSION-LIMIT`, a new non-sensitive diagnosis, a unique `RunId`, and **no host effects or capability reads**. The request is not queued and never silently retried. Explicit leases obtained through `registry.Acquire(registry.Snapshot())` also count. When a session finishes — including cooperative cancellation, host cleanup and delayed cancellation handlers — its slot is released. Saturation does not set the unsafe-cleanup quarantine latch. A host can inspect `ActivitySnapshot().SessionLimit`, `AvailableSessionSlots`, and the monotonic saturating `CapacityRefusals` counter. Snapshots are observational, not reservations and not permission to unload plugins.

**Priority and lifecycle:** cancellation and deadline checks retain precedence at the runtime boundary; catalog maintenance rejects admission independently, and quarantined host recovery takes priority over saturation. Stale compiled catalog fingerprints are still rejected before capacity admission. The concurrency cap is enforced per registry and is not a global process-wide semaphore; hosts with multiple registries must budget overall capacity separately. This is an admission cap, not an OS thread/memory sandbox and does not interrupt noncooperative providers. The host still controls permissions, actual IO and scheduler policy.

`BeginMaintenanceAndCancelAsync` continues to close admission before requesting cooperative cancellation, waits for sessions **and** synchronous cancellation callbacks to drain, and grants its exclusive maintenance permit only when cleanup is safe. No provider change can be made on mere absence of a running user script while an underlying lease remains active. Host recovery must still be acknowledged explicitly on unsafe cleanup.

## Public named options for running an entry point

The legacy `RunAsync(...)` overload and its named/positional arguments remain unchanged. A new convenience API groups related budgets for host applications without requiring a long ordered list of parameters:

```csharp
var settings = new MacroExecutionOptions {
    EntryName = "Check",
    EntryArguments = new[] { MacroValue.From("screen") },
    MaxDuration = TimeSpan.FromSeconds(15),
    StepLimit = 100_000,
    MaxHostOperations = 500,
    MaxRequestedWait = TimeSpan.FromSeconds(10),
    MaxLiveBindings = 500,
    MaxLiveStringBytes = 262_144,
    CaptureTrace = true
};
var result = await new MacroRuntime().RunWithOptionsAsync(
    compiledProgram, registry, host, settings, cancellationToken);
```

`MacroExecutionOptions` also exposes `RandomSeed`, `MaxStringBytes` and `MaxLogEventsPerMinute`, with the same defaults as the original overload. Its members are mutable for ergonomic setup. The runtime **reads all members synchronously** when invoked and freezes `EntryArguments` into a bounded, indexed copy (never through the caller's enumerator) before awaiting host actions; later changes to the options or to the caller's argument array do not affect an already started attempt. Malformed collection counts or indexers return a redacted `MM2-E-ENTRY-ARGS` result with no host effects. Do not mutate the options *concurrently with the initial method call*.

Every resource cap retains its existing downward-only validation; the named options method delegates to the original execution path. Zero or relaxed limits throw `ArgumentOutOfRangeException` before any provider/host effect. Do not treat public API validation exceptions as completed `MacroRunResult` instances. Values from an untrusted UI should be validated before calling Core.

## Evidence and non-goals

New smoke scenarios cover capacity boundaries, saturation before side effects, lease accounting, cancelled admission recovery, maintenance while saturated, independent registries, options/legacy parity, negative limits and argument snapshotting. An external `CoreConsumer` exercises both APIs while referencing only Core. All new cases require native .NET execution for PASS. This change does **not** add a task queue, OS-level memory isolation, Windows automation or any dependence on FastFingers.

## Opt-in asynchronous session admission (RUN000049 candidate)

A host can opt into waiting for registry capacity without polling, changing the
language grammar, or blocking the caller thread. The default behavior remains
an immediate `MM2-E-SESSION-LIMIT` fault for a saturated registry.

```csharp
var registry = new CommandRegistry(maxConcurrentSessions: 2, maxAdmissionWaiters: 4);
var result = await new MacroRuntime().RunWithOptionsAsync(
    compiledProgram, registry, host,
    new MacroExecutionOptions { WaitForCapacity = true, MaxDuration = TimeSpan.FromSeconds(20),
        MaxAdmissionWait = TimeSpan.FromSeconds(3) },
    cancellationToken);
```

- A waiter does **not** own a session slot, access the host, or create effects.
- Admission wakes when a session frees a slot; it rechecks the catalog revision,
  maintenance and cleanup-quarantine state under the registry lock before entering.
- Pending waits count toward the *same* execution deadline. Owner cancellation returns
  `MM2-E-CANCELLED`; deadline expiration returns `MM2-E-TIME-BUDGET`. Neither
  consumes a slot or counts as an immediate capacity refusal.
- Maintenance preempts queued execution with `MM2-E-CATALOG-MAINTENANCE`. An unsafe
  host cleanup/acquisition preempts it with `MM2-E-HOST-RECOVERY` until explicit recovery.
- At most `maxAdmissionWaiters` tasks may be queued, default 256, range 1..4096.
  A saturated queue returns `MM2-E-SESSION-QUEUE-LIMIT` without host access.
- `ActivitySnapshot()` exposes `PendingAdmissionWaiters`, `AdmissionWaiterLimit`
  and saturating `AdmissionWaitRefusals`. Existing `CapacityRefusals` counts only
  immediate (not opt-in) session denials. These counters are observational, not
  unload permits or guarantees of future admission.
- Admission is **FIFO among opted-in queued callers**. A newly arriving direct
  `RunAsync` cannot take a slot that belongs to a waiting caller; it gets the
  ordinary immediate `MM2-E-SESSION-LIMIT` refusal. A normal capacity release
  signals only the queue head (avoids waking every waiter). A cancelled head
  transfers any free capacity to the next waiter. Maintenance or an unsafe host
  condition wakes the whole queue to return a safe error before host access.
  FIFO is queue-admission order, **not** a guarantee of the order in which
  async host callbacks finish or OS threads are scheduled; calls that never
  queued can execute independently when no queue is pending.
- `MacroExecutionOptions.MaxAdmissionWait` optionally bounds **only** the
  queue wait (positive up to ten minutes) and requires `WaitForCapacity = true`.
  Exceeding that bound yields `Faulted / MM2-E-ADMISSION-TIMEOUT`, with no
  provider effects. The existing `MaxDuration` continues to apply from the
  beginning of the attempt and wins if it expires first (`BudgetExceeded /
  MM2-E-TIME-BUDGET`). Owner cancellation retains `MM2-E-CANCELLED` priority.
  Admission timeout is not a way to interrupt an admitted host callback.
- When `CaptureTrace = true`, the bounded trace may contain
  `AdmissionRequested`, `AdmissionGranted`, and `AdmissionTimedOut`; all are
  argument-free and do not disclose host data.

No claim of native acceptance is made until a .NET build and the Smoke/consumer
regression suite execute against the exact SHA.
