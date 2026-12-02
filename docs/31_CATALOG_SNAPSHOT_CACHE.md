# MiniMacro2 — revision-scoped immutable command catalog

`CommandRegistry.Snapshot()` returns the same immutable `CommandCatalog` instance
while the registry's catalog revision is unchanged. This is a **public observable
optimization**, not a cache that weakens binding or security checks.

Previously both `Snapshot()` and each runtime session admission independently
rebuilt the entire catalog inventory, sorted thousands of commands, computed its
SHA-256 fingerprint, and allocated inspector metadata even when no provider
had changed. Such repeated O(*number of exports*) work unnecessarily amplified
the cost of short macros and concurrent starts.

The registry now stores one immutable snapshot per revision under its existing
lock. Admission compares a compiled program's registry identity, generation,
and fingerprint to that snapshot. No separate catalog is constructed for each
run. Every successful catalog mutation publishes a new snapshot, including
ordinary registration, direct/guarded provider removal, replacement, full
reload, maintained changes, and prevalidated plan commits.

The new inventory and its fingerprint are constructed **before** the registry's
current catalog is changed. The registry then swaps in the prepared dictionary
and cached inventory under a single lock, rather than clearing and repopulating
the old live dictionary. A failed validation, stale/foreign revision, or a
legacy removal of a nonexistent provider preserves the same snapshot and does
not invalidate compiled scripts. A successful callback replacement advances
the registry generation even if portable contract metadata and fingerprint
remain equal. A snapshot from another registry is never authorized solely by
a matching fingerprint.

Both `Commands` and `Providers` remain detached immutable views: callers may
retain old snapshots for display or comparison, but must recompile before
executing against a changed registry. Host callbacks, capability enforcement,
maintenance admission, terminal shutdown, and unsafe-cleanup quarantine retain
their existing checks.

## Acceptance evidence required

`CatalogSnapshotCacheTests` covers empty catalogs, direct and version-guarded
unload, no-op/stale/failed transactions, preflight plans, maintenance commits,
reinstallation with the same fingerprint, parallel readers/writers, cross-
registry rejection, and execution with 1024 exports. The separate
`CoreConsumerCatalogCacheChecks` verifies the public behavior with **only**
`MiniMacro2.Core` referenced. Tests are C# source until actual
`dotnet build` and `dotnet run` succeed; static audit alone is not a PASS.
