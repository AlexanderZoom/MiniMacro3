# MiniMacro2 RUN000003 — architecture review

## Ownership

- `Hosting/CommandRegistry`: registration epoch and registry identity, active-session leases, provider removal. `CommandCatalog` carries immutable binding origin metadata and retains its portable descriptor fingerprint.
- `Semantics/ExpressionTypeInference`: local value type inference with unknown-safe fallback.
- `Semantics/AssignmentAnalysis`: conservative invalidation of types assigned in conditional/loop bodies; separate responsibility from diagnostics.
- `Semantics/SemanticChecker`: checks command arguments, boolean conditions/operators, waits, loop arguments before execution; does not add syntax or FastFingers coupling.
- `tests/MiniMacro2.Smoke`: 10 new mock regression scenarios for stale callback safety, cross-registry binding, typed locals, flow control, boolean/duration checks, duplicate parameter diagnostics.

## Design invariants

A compiled program may execute only with the original registry and unchanged registration generation, even if a provider is removed and re-registered with identical IDs, version and signatures. This prevents an old `CompiledProgram.Catalog` from invoking a stale delegate. Active sessions still defer unload. Type inference rejects only statically known mismatches; branch/loop assignment invalidates inferred types, with unknown values checked at runtime.

## Status and risks

Static checks pass, production files stay under 300 lines, Core has no Automation reference. Local .NET SDK unavailable. GitHub ref update was blocked by tool safety checks; a new Git commit object was created but **main remains unchanged**. No new GitHub CI was run. Therefore no new functional acceptance ID is certified DONE, and QUALITY_GATE remains NOT_PASSED. Next run must reconcile GitHub main and Library checkpoint without force push; continue SDK testing when permitted.
