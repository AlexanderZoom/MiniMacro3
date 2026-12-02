# RUN000092 — EXE execution safety and acceptance

This checkpoint exercises the independent MiniMacro2 runtime, not a Windows GUI
or a live FastFingers session. The language grammar and command catalog API
remain unchanged. The package includes complete positive, negative and mock
end-to-end tests for ten unverified execution acceptance IDs.

## E2E test ownership

- `ExecutionMatrixConformanceTests.cs` verifies `EXE-01..05` and `EXE-08..12`.
  `EXE-06` and `EXE-07` remain accepted from earlier evidence and their
  existing clock/polling regression tests still run.
- `CoreConsumerExecutionMatrixChecks.cs` repeats action dispatch, cancellation,
  quotas, concurrency and safe errors from a standalone Core-only C# assembly.
  It does not reference the optional `MiniMacro2.Automation` package.
- `scripts/ci-dotnet.sh` also runs the actual public CLI, checks the order of
  nested procedure effects, and asserts exit status and the precise absence of
  a second log after a host-operation budget rejection.

## Safety obligations and limits

- **Ordering:** Core executes registered Automation actions and nested script
  procedures exactly once, resuming in the correct caller. A selected macro
  never runs implicitly when the `script` entry is used.
- **Reproducibility:** fixed RNG seed and a deterministic mock-clock result
  in identical traces; real clocks, external services and plugins can differ.
- **Cancellation and unload:** nested plugin cancellation prevents subsequent
  effects, held keys are released by host cleanup, and provider mutation is
  refused while active calls retain the catalog. Callback unload is allowed
  only after the affected run has drained.
- **Limits:** step count, wall-clock deadline, host-operation reservations,
  requested wait, live bindings, UTF-8 string storage and call depth are
  bounded. Failure cannot execute later commands or evade the resource limit.
  Call-depth violations produce a *controlled Faulted diagnostic* while the
  other budget violations produce `BudgetExceeded`; do not conflate these.
- **Host failures:** plugin and host exceptions become controlled faults with
  stable codes, source locations, callback identity and nested call stacks,
  never raw exception messages or secret script arguments.
- **Sessions:** the same compiled program executes independently on concurrent
  hosts; a registry update cannot silently retarget active callback bindings.

## Evidence status

These are authored assertions until *the exact published GitHub commit* has
finished real `dotnet restore`, Release build, Smoke, CoreConsumer and CLI.
Acceptance DONE can be granted only after per-case log verification, while
retaining existing 39 verified criteria and 76 original acceptance identifiers.
No physical keyboard or mouse events are sent by these tests.
