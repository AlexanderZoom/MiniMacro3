# Multi-capability plugin contracts and arity-aware default admission

This document specifies the current Core API/source behavior, not an implementation
of FastFingers plugin loading. Core remains a standalone `netstandard2.0` library;
no Automation assembly is necessary for the examples.

## Register a command requiring more than one host permission

```csharp
var registry = new CommandRegistry();
registry.Register(new CommandDescriptor(
    "org.example.audio", "1", "notify", "audio_notify", CommandKind.Action,
    1, 1, "audio",
    async (host, values, cancellation) =>
    {
        await host.LogAsync(values[0].AsString(), cancellation).ConfigureAwait(false);
        return MacroValue.Unit;
    },
    argumentTypes: new[] { MacroValueKind.String },
    additionalCapabilities: new[] { "network", "device-output" }));
```

`Capability` preserves the existing single-permission API. The new public
`Capabilities` list is an immutable, ordinally sorted set containing the
primary permission (if nonempty) and every additional one. When both are
unspecified, the set is empty. Each identifier must be nonempty, valid UTF-8,
no longer than 256 UTF-16 characters and contain no whitespace/control
characters. Duplicate requirements, including duplication of the legacy
primary, are rejected during descriptor construction. At most 16 permissions
may be required by a command. Input lists are copied; modifying a host-owned
list after registration cannot silently change the accepted contract.

The library checks **all** required permissions twice: during entry-specific
preflight before any script-visible side effect and immediately before each
invocation (to catch revocation). The permissions are *conjunctive*, not
alternatives. The host retains ownership of permission policy and grants;
Core does not sandbox untrusted provider DLLs. Missing permissions report
`CapabilityMissing`, `MM2-E-CAPABILITY`, the source span and safe provider and
command IDs. Runtime faults and traces never include arguments by default.

The editor-facing `registry.Snapshot().Providers` inventory includes both
`CatalogProviderInfo.Capabilities` (union across exports) and
`CatalogCommandInfo.Capabilities` (per-export list). Changes to required
permissions affect the catalog fingerprint and force revalidation/recompilation
of existing compiled programs. The registry still holds active-session leases
until callbacks and cleanup complete; hosts must cancel/await affected sessions
before unloading a plugin. A deadline is cooperative: Core cannot forcibly
terminate a third-party callback that ignores cancellation.

## Literal defaults and conservative admission

Optional parameter defaults in MiniMacro2 are **literal constants only**
(number, bool, string or duration), not calls to plugin functions. The compiler
rejects `proc Example(x = plugin_predicate())` with `MM2-E-PARAM-DEFAULT`.
This rule is deliberately preserved: dynamic host calls cannot be hidden inside
parameter initialization and the existing conservative capability walk remains
unchanged. Runtime preflight checks reachable plugin actions and functions from
the selected entry/call graph before running any script-visible effect.

When a host revokes one permission between two provider calls, the second call
returns `CapabilityMissing` even if preflight originally succeeded. The host is
responsible for cancelling sessions, allowing cleanup and waiting for the registry
quiescence gate before replacing or unloading callback-bearing providers.

## Tests and operational limits

The public Core-only consumer, independent mock-host Smoke scenarios and
Linux CLI are the intended acceptance gates. Test sources are not evidence of
PASS until native .NET compilation and execution succeed. There is no new
syntax keyword or dependency on `MiniMacro2.Automation` in Core.

### Untrusted metadata collections at registration

Host-provided `IReadOnlyList<string>` capability requirements and typed argument
lists are consumed through their bounded `Count` and indexed elements, not
through a separate potentially divergent enumerator. The constructor validates
those exact indexed values and stores immutable copies. Later mutation of the
original lists never changes permission preflight, binding, runtime argument
types, or catalog fingerprints. A malformed indexed value is rejected before
registration, even when an untrusted enumerator would claim it was valid.
This consistency check is not a sandbox for executing untrusted plugin code;
the embedding host still owns plugin isolation and permission policy.

## Host-owned capability inventory safety (RUN000082)

The `IExecutionHost.Capabilities` collection is an untrusted, dynamically
changing inventory. Independent Core now uses a bounded snapshot (maximum 512
advertised entries and exact `Count`/enumerator agreement) at preflight and a
fresh bounded snapshot before each registered command invocation. All required
capabilities of a command are checked against **one coherent inventory**, not
separate reads of a mutable host property. Malformed/throwing metadata is
redacted (`MM2-E-PREFLIGHT` before any effects,
`MM2-E-HOST-CAPABILITY` at invocation). A removed capability returns
`MM2-E-CAPABILITY` rather than executing the provider callback.

See `40_BOUNDED_HOST_CAPABILITY_SNAPSHOT.md` for limits, cancellation,
noncooperative-host limitations, and independent executable regression cases.
