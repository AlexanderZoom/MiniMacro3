# Provider-owned metadata collections — fail-closed snapshot boundary (RUN000087)

MiniMacro2.Core may be embedded in a host that loads third-party command providers. A provider can hand the host a .NET collection whose `Count`, indexer, enumerator (`GetEnumerator`, `MoveNext`, `Current`, `Dispose`) is stateful, inconsistent or throws. Validation and publication must never rely on a second read of such a collection.

## Contract

* `CommandDescriptor.argumentTypes` and `additionalCapabilities` are read by `Count` plus **one bounded indexed read per item**. The enumerator is not used. The validated values are held in an immutable descriptor-owned array/list, unaffected by subsequent plugin mutation.
* Provider batches, batch-of-batches, provider ID removal lists and optimistic transaction `expectedVersions` are enumerated once into **bounded arrays before validation and catalog publication**. 4,096 is the maximum total catalog export count and the upper bound per input enumeration; optional capability metadata is limited to 16.
* A collection callback throwing at any point is converted into a **non-nested `ArgumentException` with the parameter name** and a fixed, safe message. Its original exception message or stack is never copied into host-visible diagnostic output. Invalid descriptors, duplicate providers and capability names retain their separate semantic validation rules.
* If staging fails, the registry's revision and runnable callbacks are unchanged; no partially registered provider and no new host effects result.
* A `null` collection still receives the usual `ArgumentNullException`; internal out-of-memory failure is not disguised as routine bad metadata.

This is a public API robustness boundary, **not** a sandbox for running untrusted .NET plugin code. The application controls plugin installation, permissions and lifecycle. Core never imports Automation or FastFingers.

## Verification

Smoke `ProviderAdversarialCollectionsTests` exercises exception-bearing Count/indexer and every enumerator phase, over-limit/never-ending provider exports, unchanged catalog identity, successful follow-up compilation/execution and guarded update. CoreConsumer independently repeats rejected type, export and optimistic-version-guard metadata and executes the original plugin command without referencing Automation. Legacy `ProviderMetadataSnapshotTests` and the catalog transaction suite remain required regressions.

A test exists in source does **not** establish PASS: cite an executed CI job for the exact published tree/commit before advancing acceptance evidence. The existing 76-ID acceptance ledger is unchanged by this note.
