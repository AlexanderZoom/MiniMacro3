# MiniMacro2 RUN000079 — scoped architecture and safety review

## Reason for change

A direct provider registration stages untrusted plugin exports outside the registry lock. RUN000078 prevents publication *during* terminal shutdown or exclusive maintenance, but a short maintenance interval could open and close while the plugin iterator was blocked. The original catalog revision would then remain unchanged, allowing old exports to be published after the plugin was retired. Concurrent direct writes could similarly publish stale data based on an older observation.

## Ownership and invariants reviewed

- `ProviderMutationGeneration` owns the per-registry admission epoch and immutable stamps. No global/static mutable state and no plugin invocation.
- `CommandRegistry` owns the synchronization lock and existing atomic catalog publication; it captures catalog generation plus admission epoch before entering an external iterator and rechecks both after returning under the same lock.
- `ProviderMaintenanceGate` still owns exclusive leases; its successful `Begin` advances the epoch while the registry lock is held, even when the maintenance interval does not alter the catalog.
- Unsafe cleanup report/recovery also advances the epoch on actual state transitions. Terminal shutdown permanently denies publishing via its existing gate.
- `ProviderCatalogBuilder` owns validation/building for staged exports. `ProviderCatalogMutation` owns provider removal by stable ID; a missing provider does not advance the catalog generation.
- Direct registrations report stale admission with a safe `InvalidOperationException`. Optimistic `TryReplaceCatalog` returns `false` instead of publishing after a maintenance epoch change.
- A plugin iterator already executing cannot be forcibly interrupted by Core. Host unload must retain its object until the pending call returns.

## Refactoring review against the 54-section standard

An initial idea to split `CommandRegistry` into C# `partial` declarations was **rejected** because it would keep one large state space and disguise an oversized type. The final design uses ordinary cohesive collaborator types and keeps `CommandRegistry` a single file. No God Object expansion was introduced by the epoch. The existing `CommandRegistry` still contains 798 handwritten lines, above the 500-line review threshold but under the mandatory 800-line limit. Its next architectural refactor should move session admission coordination behind an ownership boundary rather than scatter methods across partial files. This review is not a waiver of the 800-line hard limit.

## Verification boundaries

Smoke and independent CoreConsumer positive/negative and concurrency scenarios have been authored; without an available .NET SDK their native execution is `NOT_EXECUTED`. Static analysis, branch ancestry, Git fsck, source archive byte parity and Library readback must be reported separately; none substitute for native acceptance or DONE evidence.
