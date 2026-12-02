# Host capability and interface integrity — RUN000088

## Purpose and scope

This is a defensive contract at the **host/plugin trust boundary**, not a host
permission grant or an attempt to sandbox plugins. The application remains the
sole authority for granting and revoking rights. Core and the optional Automation
library remain independent of any FastFingers plugin loader or GUI.

## One capability identifier contract

A `CommandDescriptor`'s primary and additional capability requirements and the
runtime `IExecutionHost.Capabilities` advertisement use the same validation:

- non-null, nonempty, no more than 256 UTF-16 code units;
- no whitespace, control characters, or ill-formed UTF-16 surrogate sequences;
- valid non-ASCII Unicode identifiers remain legal and case-sensitive;
- no duplicate capability requirements **or** duplicate host advertisements.

The provider's capabilities are frozen when the descriptor is constructed.
The host list is not trusted as immutable. Before any script effect requiring
capabilities, the runtime builds a bounded, single-read snapshot of its
advertised set (maximum 512 entries). A second invocation gets a fresh
snapshot: a host which revokes an advertised permission, or starts publishing
invalid or duplicate entries, cannot continue executing the protected plugin
callback using only its earlier preflight result. This is a preflight and
invocation boundary; a host must still enforce its own authorization policy
within callbacks because any check preceding a callback has a TOCTOU window.

A malformed host inventory at preflight fails with `MM2-E-PREFLIGHT` before
any macro side effect. Corruption detected after an earlier unprotected script
action fails the protected invocation with `MM2-E-HOST-CAPABILITY`, without
executing the plugin. Thrown `Count`, `GetEnumerator`, `MoveNext`, `Current` and
`Dispose` exceptions are not propagated as public host error text. Owner or
maintenance cancellation takes precedence when its token is set. `log` and
other operations which need no plugin capability do not inspect unrelated host
metadata.

## Required host interfaces

When an export requires a specific host interface through a host-bound
`CommandDescriptor` invoker, `requiredHostInterface` must be a **closed**
interface type. Open generic definitions such as `IReadOnlyList<>`, classes,
and legacy non-host-bound invokers are refused during descriptor construction.
A closed interface absent from the actual host still fails before invocation
with `MM2-E-HOST-CONTRACT` (preflight may report the same absence with
`MacroRunStatus.CapabilityMissing`). No unsafe reflection-based plugin loading
or automatic privilege escalation occurs.

## Evidence requirements

- `HostCapabilityIntegrityTests` exercises duplicate, malformed, post-preflight,
  Unicode, broken iterator and interface cases with mock effects.
- `CoreConsumerCapabilityIntegrityChecks` validates the same boundary from an
  independent Core-only client without referencing Automation.
- `HostCapabilitySnapshotTests` remains the bounded Count/infinite enumeration,
  cancellation and snapshot-revocation regression suite.

Actual build/Smoke/negative/E2E/CoreConsumer/CLI results must be recorded only
after running the exact GitHub SHA. The separate 76-ID acceptance register is
not automatically advanced by the presence of these source-authored cases.
