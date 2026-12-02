# Provider input admission before plugin enumeration

This contract is part of the independent `MiniMacro2.Core` host/plugin boundary.
It does **not** load or unload third-party DLLs. The owning application is responsible
for retaining plugin objects until their registration/replacement callbacks have
returned and for removing them only after all execution and maintenance leases drain.

## Direct provider mutations

`RegisterProvider`, `RegisterProviders`, `ReplaceProvider`, `ReplaceProviderIfVersion`,
`ReplaceProviders`, `ReplaceCatalog`, `RemoveProviders`, and `TryReplaceCatalog` first
check whether the registry allows ordinary catalog writes. A terminal shutdown,
exclusive maintenance window, active macro session or unsafe host cleanup refuses
the operation **without enumerating the supplied plugin collection**. Missing
required collections still produce `ArgumentNullException`.

`ReplaceProviderIfVersion` checks the current provider and expected version before
asking an older plugin for its exports. `TryReplaceCatalog` likewise checks the
expected registry-specific `CatalogRevision` before enumeration, returning `false`
for a stale revision without invoking the external iterator.

All mutations check their admission state and revision/version guards **again**
after collecting and validating the bounded export snapshot. A shutdown, another
host's catalog update, or maintenance that begins during enumeration therefore
prevents the older operation from publishing any commands. Publication remains
atomic; the previous catalog and compiled scripts are unchanged on rejection.

## Exclusive maintenance

`CommandCatalogMaintenance.TryReplaceCatalog` checks ownership, terminal state,
quiescence, and expected revision before enumerating plugin exports, then checks
again before commit. Calling it after disposal or after terminal shutdown never
invokes a provider iterator. A stale revision returns `false` without enumeration.

## Concurrency and trust boundary

This is an **early refusal and atomic commit guarantee**, not an in-process
sandbox. If a plugin iterator *already started* before shutdown or maintenance,
Core cannot forcibly interrupt its synchronous code. The host must keep the
provider loaded until that call returns. Core does not hold its registry lock
while executing the iterator, so shutdown and maintenance remain responsive.
After enumeration finishes, a second admission check prevents late publication.

Tests: `ProviderMutationAdmissionTests` (terminal, maintenance, cancellation-like
ownership races, concurrent version/revision changes, positive execution), and
`CoreConsumerProviderInputAdmissionChecks` (pure Core downstream use).

## Maintenance epochs and delayed plugin enumerators

The registry now captures a **catalog generation and per-registry lifecycle epoch**
when a direct provider operation is admitted. The lifecycle epoch changes as soon
as an exclusive maintenance interval begins and when unsafe cleanup is reported
or acknowledged. A direct operation that began enumerating a plugin before the
interval cannot publish **after the interval has ended**, even if the catalog
revision and provider versions were left unchanged. Ordinary concurrent catalog
commits likewise invalidate earlier direct enumeration snapshots.

An invalidated direct operation throws `InvalidOperationException` with a stable,
non-sensitive "superseded during enumeration" explanation; the host may retry
using **fresh exports from the currently loaded provider**. Optimistic
`TryReplaceCatalog` returns `false` in this situation, as for other stale
revision checks. No catalog revision is advanced by a refused transaction.
Maintenance-lease operations retain their exclusive ownership semantics.

This does not interrupt synchronous plugin enumerators already executing:
application-owned unload must keep plugin objects alive until all in-progress
registration calls have returned. The epoch is private to the owning registry,
so maintenance of one application instance does not invalidate another.

Implementation ownership: `ProviderMutationGeneration` owns the lifecycle
stamp, `ProviderCatalogBuilder` validates staged exports, and
`ProviderCatalogMutation` owns provider-removal indexing. `CommandRegistry`
continues to own locking, runtime admission, and atomic catalog publication.
The 800-line production limit and 500-line decomposition-review threshold
remain enforced; splitting into cosmetic `partial` classes is not permitted.
