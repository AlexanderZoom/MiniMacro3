# RUN000091 — SEM-01..SEM-12 independent semantic acceptance

This run validates the **existing** Core language with new end-to-end acceptance
scenarios, rather than creating a second binder or a new execution engine.
The user-defined language and public registration interfaces remain unchanged.

## Executable evidence

- `tests/MiniMacro2.Smoke/SemanticMatrixConformanceTests.cs` owns twelve grouped
  positive and negative cases for `SEM-01..SEM-12`.
- `tests/MiniMacro2.CoreConsumer/CoreConsumerSemanticMatrixChecks.cs` verifies
  lexical shadowing, positional literal defaults, static type rejection, and
  stable catalog binding **without referencing Automation or FastFingers**.
- `scripts/ci-dotnet.sh` checks a real CLI script, expects precise visible
  values, and rejects a program with two semantic errors (exit 1) before
  executing any of its otherwise valid host actions.

## Contract boundaries

- Locals belong to lexical blocks; nested declarations may shadow but never
  leak into an outer block. Unknown assignment, duplicate local declaration,
  read-before-initialization and nonconstant optional parameters are errors.
- Conditions and `not` take `bool`; arithmetic is numeric, strings are
  explicitly converted via `text`, and comparisons require compatible kinds.
- A compiler error means **no executable program**. Runtime arithmetic
  faults (zero denominator or numeric overflow) are controlled `Faulted`, not
  successful calls. They must not execute subsequent host effects.
- Arguments execute left-to-right once, with arity validated during binding.
  Functions may supply values; procedures returning `unit` cannot be consumed
  as expressions. `run` may execute a non-value-returning procedure.
- The host command registry is versioned. A compiled program holds its
  snapshot; incompatible provider updates require recompilation and must not
  call stale callbacks. Colliding export names and reserved source names fail.
- Recursive procedure invocations have a maximum depth of 64; the 65th nested
  call fails with a safe code and call stack.

## Reporting and acceptance

All test names are authored fixtures, **not proof of PASS** until their exact
published GitHub commit SHA successfully passes the native .NET build, Smoke,
CoreConsumer and CLI gates. Preserve the existing verified DONE IDs and only
mark SEM criteria after inspecting the real job log and corresponding matrix.
