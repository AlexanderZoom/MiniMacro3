# RUN000004 architecture review

Ownership: `Semantics.CommandRequirements` computes entry-reachable host command dependencies; `Runtime.MacroRuntime` validates selected entry and preflights only that dependency closure; `Semantics.SemanticChecker` rejects assignment to loop indices; `Runtime.Scope` guards indices during execution. Parser, provider registration, and public command descriptors unchanged.

Dependency collection is conservative across branches, loops, nested expressions and transitive procedure calls. Recursion is guarded by a visited set. Unused declarations no longer cause false capability denials. Missing capabilities for reachable commands still prevent any script effects. Entry validation precedes preflight. Loop index shadowing via a local in a nested scope is legal; mutation of the actual index is not.

No new external dependencies or public breaking changes. Core remains independent of Automation/FastFingers. No God Object, partial classes, or handwritten production file over 800 lines. `tests/MiniMacro2.Smoke/Program.cs` now has 462 lines, which merits splitting by test domain before growing much further.

Native .NET build/format/analyzers and nine new E2E tests are NOT_EXECUTED for the new SHA. Do not claim new behavior proven. Existing 35 tests PASS only on older GitHub commit c7d211c, run 38482085814. Quality gate NOT_PASSED.
