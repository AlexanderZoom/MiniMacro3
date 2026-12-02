# MiniMacro2 — safe provider maintenance for an independent host

Core exposes an **admission barrier and quiescence lease** to coordinate plugin
updates. This is optional for application startup, but recommended when plugin
DLLs or callbacks may be unloaded while macros are active.

## Lifecycle, with no FastFingers dependency

1. The host marks the plugin for retirement and **cooperatively cancels its
   running macro sessions**. It must keep the plugin loaded until their callbacks
   and host cleanup finish. Core does **not** terminate plugin threads.
2. The host calls `registry.BeginMaintenanceAsync(token)`. This atomically closes
   admission to new `MacroRuntime.RunAsync` attempts. It asynchronously waits
   for all existing Core execution leases to finish (no polling or busy-wait).
3. The host **checks actual results** of the cancelled executions. A failed
   input/resource cleanup may still require external recovery. A quiescent registry
   alone cannot prove the safety of unloading an arbitrary native plugin or DLL.
4. During the resulting `CommandCatalogMaintenance` window, the host may inspect
   `Snapshot()` and atomically `TryApplyChanges(revision, changes)` or
   `TryCommitPlan(plan)`, or atomically `TryReplaceCatalog(revision, providerBatches)`
   for a complete provider inventory refresh (including an empty catalog). Ordinary catalog mutators are rejected, preventing
   competing host updates. A stale revision or provider-version guard returns
   `false` without publishing half a catalog.
5. The host disposes the maintenance window. New runs can now begin; previously
   compiled macros referencing old catalog revisions fail `CatalogMismatch` and
   **must be recompiled** before their first external effect.

Example (simplified host orchestration):

```csharp
// First cancel the affected macro sessions and await their completion / cleanup.
// If any cleanup reports failure, do not unload the plugin DLL.
using var maintenance = await registry.BeginMaintenanceAsync(cancellationToken);
var current = maintenance.Snapshot();
var changes = new ProviderCatalogChanges(
    additions: new[] { newProviderExports },
    replacements: Array.Empty<IEnumerable<CommandDescriptor>>(),
    removals: new[] { "old.provider.id" },
    expectedVersions: new[] {
        new KeyValuePair<string, string>("old.provider.id", "1.0")
    });
if (!maintenance.TryApplyChanges(current.Revision, changes))
    throw new InvalidOperationException("Provider catalog changed; retry reconciliation");
// Exit the using scope before compiling and running new macros.
```

The host controls plugin loading, permissions, process isolation and actual
unloading. The Core registry does **not** load external assemblies, grant
capabilities, cancel sessions on the host's behalf or guarantee that a malicious
callback cooperates with cancellation.

## Safety properties

- `registry.ActivitySnapshot()` provides lock-consistent `ActiveSessions`,
  `MaintenanceActive`, and `Revision` for host diagnostics. These are **read-only
  observations**, not an unload permission; the maintenance lease is authoritative.
- Maintenance **blocks new sessions immediately**, even while waiting for older
  sessions to drain. Such runs return `Faulted` with
  `MM2-E-CATALOG-MAINTENANCE`, without invoking external commands.
- The pending async wait can be cancelled. Cancellation reopens admission and
  leaves the current provider catalog and its revision unchanged. The host may
  retry later; old completed sessions are not replayed.
- Only one maintenance owner is accepted. A duplicate owner request fails
  without changing the first owner's window. The successful lease is idempotently
  disposable; an expired handle cannot mutate the catalog.
- Existing sessions hold their immutable provider callbacks. Registry update
  operations cannot run until **every** active lease is released.
- Maintenance update operations preserve the same atomic validation, provider
  version checks, no-op rules and fingerprint semantics as ordinary transactions.
  Full catalog replacement uses an optimistic revision guard and validates all
  provider batches before publication; a rejected replacement leaves the previous
  generation, callbacks and compiled programs unchanged. An empty full replacement
  is an explicit unload and invalidates previously compiled programs.
- Runtime deadlines are cooperative: a provider ignoring its cancellation token
  can prevent quiescence. Do not force-unload an executing plugin merely to
  satisfy a timeout. Cancel the maintenance wait if the host cannot guarantee
  quiescence; no new catalog state is committed automatically.

## Verification (source authored; native result is separate)

`ProviderCatalogMaintenanceTests` covers live callback draining, waiting for
asynchronous host cleanup to finish before admitting a provider unload, blocked runs,
version upgrade, old-compiled-program invalidation, cancelled admission barrier,
exclusive owner, obsolete plans, provider collision rollback, full catalog reload,
empty full unload and **two** active sessions. `MiniMacro2.CoreConsumer` covers a real standalone caller without
referencing `MiniMacro2.Automation`. Neither source test counts as PASS until a
native .NET build and execution succeeds for the exact commit SHA.
