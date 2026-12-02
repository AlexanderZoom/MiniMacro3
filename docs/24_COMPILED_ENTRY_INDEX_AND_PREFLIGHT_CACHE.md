# MiniMacro2 — compiled declaration index and entry-scoped preflight cache

Status: SOURCE IMPLEMENTED / NATIVE .NET NOT_EXECUTED. This is an internal
optimization; no source syntax, public entry overload or Core/Automation boundary
is changed.

## Motivation and correctness constraints

The runtime previously scanned `ScriptDocument.Declarations` for every
procedure invocation and entry dispatch, and built a new declaration dictionary
and traversed the transitive command/capability graph for *every* execution.
On projects with many declarations or repeated calls, work grew with total
script size even for one small selected macro.

`CompiledProgram` now builds an ordinal, private declaration index once, at
successful compilation. Runtime procedure calls and named entry dispatch use
this index, retaining exact case-sensitive resolution and the same diagnostics
for unknown entries. A shared compiled program also lazily computes immutable
host command requirements for its implicit script and each *declared* named
entry, protected by one short-lived lock. Unknown runtime entry names are
rejected **before** preflight and never added to the cache.

The cache retains **metadata only**, never results of probing a real host.
Every execution still:

1. Acquires the registry session and checks catalog identity/generation.
2. Validates selected entry and argument count/types and budgets.
3. Checks required capabilities and host contracts against the **current
   execution host**, before any effects.
4. Rechecks capabilities and cancellation immediately before each provider
   callback; a cached plan cannot authorize a stale or incompatible host.
5. Holds a registry lease until macro callbacks and cleanup are complete.

The private cache is bounded by the finite set of compiled declarations plus
one implicit-script plan, not the number of attempted unknown names or the
number of runs. Catalog mutation requires recompilation; old plans cannot
bypass `MM2-E-CATALOG` generation mismatch. Other projects, including
Automation and FastFingers, do not participate in the index.

## Evidence authored (not native-executed)

- `CompiledProgramDispatchTests`: long forward declaration calls, six repeated
  alternating entry selections with distinct capability requirements, implicit
  script isolation, 48 parallel runs sharing one compiled program, provider
  upgrade invalidation, unknown/case-mismatched entries, 160 uncalled procedure
  declarations that must not trigger external preflight.
- `CoreConsumerCompiledDispatchChecks`: independent project referencing Core
  only, checks granted/denied capabilities on the same compiled program, host
  capability revocation after a previous cache hit, catalog version invalidation,
  fresh compilation and 16 parallel independent hosts.
- Static gate, C# project XML, script Bash/YAML, Git worktree and immutable
  source checkpoint are supplemental; they cannot substitute for actual
  `.NET build / Smoke / CoreConsumer / CLI` checks on the exact commit.

No additional 76-ID acceptance DONE is claimed until required native gates
pass on the exact source SHA.
