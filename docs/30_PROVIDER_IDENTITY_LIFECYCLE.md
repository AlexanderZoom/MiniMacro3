# MiniMacro2 — provider identity contract across the lifecycle

The independent `MiniMacro2.Core` API uses one identifier contract for registering,
replacing, removing, and version-guarding host-owned provider exports. All input
is checked before an operation can mutate a catalog revision.

| Field | Allowed input | Maximum length (UTF-16 code units) |
| --- | --- | ---: |
| `ProviderId` | nonempty, strict UTF-8 representable, no whitespace/control characters | 256 |
| `ProviderVersion` | same constraints | 64 |
| `CommandId` | same constraints | 256 |

**Unicode is supported** (including multilingual provider names) if its surrogate
pairs are valid; isolated surrogate code units are rejected. IDs are ordinal and
case-sensitive. Callers should prefer stable ASCII identifiers for portability.

The restrictions apply equally to `CommandDescriptor`, `RemoveProvider`,
`RemoveProviderIfVersion`, `RemoveProviders`, `ReplaceProvider`,
`ReplaceProviderIfVersion`, `ProviderCatalogChanges.Removals`, and
`ProviderCatalogChanges.ExpectedVersions`. This includes the maintenance-window
APIs `CommandCatalogMaintenance` and `MacroExtProviderUpdate`, which accept
prevalidated `ProviderCatalogChanges` values.

**Failure contract:** malformed identity data throws `ArgumentException` before
any callback or catalog write; a rejected request does not change the revision.
Valid-but-stale version/revision guards still follow their existing documented
semantics (`false` for optimistic transactions; an explicit version-mismatch
exception for guarded direct unload). Neither validation nor a provider
identity authorizes access to host capabilities or permits an unsafe plugin DLL
unload. The host must still quiesce callbacks, recover physical input and
complete maintenance before freeing a DLL.

### Verification

`ProviderIdentityValidationTests` exercises descriptor, direct lifecycle,
transaction staging, maintenance lease, Unicode and size-boundary negative
cases with exact pre/post catalog revision and runtime behavior.
`CoreConsumerProviderIdentityChecks` executes the same public boundary from a
Core-only consumer, without a reference to `MiniMacro2.Automation`.

These cases must be executed with a real .NET SDK before they can be counted as
passing acceptance evidence. Passing a Python static audit does **not** prove
C# compilation or runtime behavior.
