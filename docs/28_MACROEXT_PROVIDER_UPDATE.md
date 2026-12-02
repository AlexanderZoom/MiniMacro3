# Coordinated MacroExt provider maintenance (RUN000065)

**Source implementation and headless tests authored.** Native .NET build, Smoke,
CoreConsumer and CLI remain **NOT_EXECUTED** for this tree until a real SDK or
GitHub CI runs it. This document does not claim verified native behavior.

`MacroExtProviderUpdate` is an optional Automation-layer orchestration boundary
for an owning application that uses **one `CommandRegistry` and one
`MacroExtEventHost`**. It does not load, unload or trust arbitrary plugin DLLs.
Core remains independent of Automation, FastFingers and GUI frameworks.

## Update with cooperative cancellation

```csharp
using MiniMacro2.Automation;
using MiniMacro2.Core.Hosting;

// The owning application already created registry and host, registered providers,
// and ensured all macros using this physical host use their session leases.
using var update = await MacroExtProviderUpdate.BeginAndCancelAsync(
    registry, host, cancellationToken);
var before = update.Snapshot();
if (!update.TryApplyChanges(before.Revision, plannedChanges))
    throw new InvalidOperationException("Catalog revision or provider version changed");
// Unload the retired provider only after its running callbacks have drained.
// The application is responsible for its own plugin DLL lifetime and permissions.
```

`BeginAndCancelAsync` closes registry admission, requests cooperative cancellation
of active macros, waits for their callbacks and cleanup, then pauses physical
host admission and waits for outstanding host leases and queued callers to drain.
The update lease keeps both admission gates closed until disposed. It exposes
`Snapshot`, `TryApplyChanges`, `TryCommitPlan` and `TryReplaceCatalog`.
`BeginAsync` is the non-cancelling variant for applications that prefer to wait
for naturally completing sessions. Both methods honor cancellation of the
*maintenance wait* without granting unsafe unload permission.

If cancellation callbacks fail or physical keyboard/mouse state is uncertain,
maintenance is refused and no catalog update is performed. The application
must complete actual physical cleanup before retrying. An update lease is
idempotently disposable; use `using` or `try/finally` to reopen both gates.
Invalid or stale provider transactions roll back without changing the catalog.
Previously compiled programs must be revalidated/recompiled after a successful
catalog mutation. New macro executions cannot enter during maintenance.

`MacroExtEventHost.BeginAdmissionMaintenanceAsync` is available separately to
owners that need to pause only physical host admission. **That lease alone is
not authority to unload a provider**: use the coordinated registry+host window
or another equivalent host-owned lifecycle protocol. Direct keyboard/text/mouse
input is refused while host admission is paused; callers invoking unrelated
legacy callbacks without a session lease remain responsible for synchronizing
them before unloading their own handlers. The owning application must not
replace event subscriptions or free a DLL while it has unleased callbacks in
flight. Multiple registries sharing one physical host require the owner to
quiesce **all** relevant registries, not just one.

## Test coverage authored

`MacroExtProviderUpdateTests` includes coordinated atomic provider replacement,
old compiled program invalidation, runtime cancellation and held-key cleanup,
external host lease drain and queued-waiter rejection, unsafe physical input
refusal and retry, cancellation while awaiting maintenance, nested-window
rejection, direct physical input denial, transaction rollback, and pre-cancelled
maintenance. Tests are synthetic; they never inject real OS input or open UI.

**Verification status:** `NOT_EXECUTED` for native .NET tests until exact-tree
build/Smoke/CoreConsumer/CLI evidence is obtained. Existing historical CI
results for other SHAs cannot promote these tests to PASS.

## Concurrency and update planning (post-RUN000065)

Both the Core-only `CommandCatalogMaintenance` and the coordinated
`MacroExtProviderUpdate` serialize their public lease operations against
`Dispose`. A concurrent disposal blocks until a synchronous catalog mutation
or preview returns. Once disposed, a lease rejects subsequent operations with
`ObjectDisposedException`; duplicate disposal is safe. Host callbacks and
provider-supplied enumerables must still be bounded/cooperative: an enumerator
that never returns prevents orderly disposal, not an excuse to unload it.

`TryPlanChanges(expectedRevision, changes, out plan)` is available on both
maintenance leases, so applications can preview and commit provider migrations
inside the already exclusive window. A plan never invokes a plugin callback;
commit validates the original revision and cannot replay a stale plan. Core
alone supplies the underlying API and does not reference Automation.

Synthetic concurrent tests exercise blocking provider enumeration, racing
lease disposal, stale/foreign plans, rollback, closed gates, and post-disposal
refusal. These tests remain authored but **NOT_EXECUTED** pending native .NET
validation of the exact code tree.

## Late terminal shutdown while acquiring the second lease

A coordinated provider update acquires the registry's maintenance lease and
then waits for the physical MacroExt host to drain. A terminal registry shutdown
may begin **during** that wait, after the first lease was acquired. Immediately
before returning the coordinated update lease, the bridge rechecks both
terminal states; if either is closed, it rejects the update and disposes the
physical and catalog leases. The catalog mutation methods also enforce terminal
state under the registry lock. This is not an atomic guarantee that another
thread cannot initiate shutdown *after* an update lease has been returned:
terminal shutdown itself then waits for that lease to be disposed.

Synthetic regression coverage includes a blocked physical session, terminal
closure between the two lease acquisitions, cancellation of the physical
maintenance wait, and verification that neither gate is leaked or reopened by
shutdown. The exact-tree native verdict remains `NOT_EXECUTED` pending SDK CI.
