# MiniMacro2 RUN000008 — architecture and quality review

Verified GitHub main `c1b4fc3b5c105e1bcbe4bdf3aac7337f2644ace2`, tree `1f712c68e811e64ad66f78cb01e91a9c52f08b65`, parent `1fa47e5d8051024dc19e1db6566a3d5a167e31b6`; CI run 38486512697 PASS (69/69 smoke, independent CoreConsumer and CLI, Release build 0 warnings/errors). GitHub result is exact SHA evidence, not inherited from old jobs.

## Scope and division of ownership

- Core stays standalone `netstandard2.0` and does not reference Automation or FastFingers.
- `ExecutionResourceBudget` owns value UTF-8 byte limit, pre-allocation string concatenation gate, and bounded log window; `ExecutionSession` owns per-session state and runtime calls; `MacroRuntime` owns cancellation/linking deadlines, preflight, and cleanup; compiler owns source text limits.
- New mock suites (`RuntimeSafetyTests`, `RuntimeBudgetTests`) are separate from the top-level test runner; runner is 464 lines; handwritten production maximum 230 lines, total 36 files.
- Host retains plugin installation, permission and unload ownership; no OS UI, modal confirmation, process escalation or forced plugin unload.

## Execution safety and evidence

- User cancellation is distinguished from cooperative deadline expiration; post-start resource cleanup remains attempted after either outcome.
- Runtime string results, including plugin returns, are measured as UTF-8 bytes; concatenation is bounded before allocating a joined string. The compiler rejects source larger than 4 MiB UTF-8 before lexing.
- Null plugin return is converted into safe provider-attributed diagnostic. Step and time limits have strict ceilings; log event limit can only be tightened.
- CI tests passing do not prove protection against noncooperative native plugins or process-wide memory exhaustion; Core is not a security sandbox.

## Remaining quality gate

`QUALITY_GATE=NOT_PASSED`: 76 acceptance IDs have not all been independently proved, no fresh `dotnet format --verify-no-changes` evidence, no real Windows GUI checks. Fixed-minute log window differs from a strict sliding-window rate guarantee. Do not suppress these limitations or claim final release readiness.

## Recovery consistency

Local engineering evidence commit follows verified local source commit `44e7c901dde23750265bacfa838fee375db9cc32`. GitHub SHA is an independent normal fast-forward commit from `1fa47e5d8051024dc19e1db6566a3d5a167e31b6`; local evidence SHA and GitHub SHA **are deliberately different lineages**. Shared 12 changed source blobs were SHA-verified identical. Preserve both chains and use this handoff rather than stale GitHub `Engineering/CURRENT_STATE.json` until synchronized by a later substantive code batch.
