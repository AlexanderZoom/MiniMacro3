# RUN000025 — execution-host isolation review

## Defect and invariant

Before this change, `AutomationProvider.Register(registry, registrationService)`
closed over `registrationService` in every action/function delegate. `RunAsync`
accepted an independent `IExecutionHost` and checked *that host's* capabilities,
but the action could execute on the unrelated registration service. This could
route input/screen operations to the wrong session and cross a host policy
boundary even if the preflight itself succeeded.

The new invariant is: **Automation callbacks use only the execution host of
the current session**. Registration selects the command-group shape; it does
not select the target for future execution. The host-bound public descriptor
overload also lets third-party providers implement this invariant without
changing Core or adding a FastFingers dependency.

## Ownership and compatibility

- `Hosting/CommandDescriptor.cs`: host-bound delegate, optional required
  interface, immutable catalog contract identity; existing two-argument
  callback remains source-compatible for intentionally host-independent code.
- `Runtime/MacroRuntime.cs`: preflight rejects a missing required interface
  before any script effect; cleanup contract retains its established priority.
- `Runtime/ExecutionSession.cs`: second host-interface check immediately before
  invocation, with attributed `MM2-E-HOST-CONTRACT` and cancellation handling.
- `MiniMacro2.Automation`: input, OCR, screen and rule callbacks resolve the
  actual runtime host, not the registration-time service. Core imports no
  Automation, GUI or FastFingers assembly.
- Host-owned provider installation/unload, capability permissions and
  cooperative cancellation are unchanged. Host-bound descriptors cannot be
  invoked through their legacy two-argument delegate property.

## Positive and negative evidence plan

`HostBoundInvocationTests` exercises separate registration/run hosts, two
concurrent sessions with one compiled program, input and screen extensions,
third-party host-bound actions, missing base/extension interfaces, missing
capabilities, plugin faults with redacted messages, pre-cancellation, legacy
callback compatibility, invalid metadata and fingerprint separation.
`MiniMacro2.CoreConsumer` independently exercises host-bound actions and
preflight denial without linking Automation. The existing smoke suite and
CLI gate remain wired through `scripts/ci-dotnet.sh`.

## Static quality and open verification

Production handwritten source files remain under 800 lines; no new God Object,
reflection-based plugin loader, process-global mutable callback target or
extra runtime dependency was introduced. `CommandDescriptor` retains its
historical long constructor for compatibility; the new overload is also
long and merits future API ergonomics review, but does not justify a breaking
refactor without native validation. A legacy two-argument plugin delegate can
still intentionally close over host-owned state; Core is not a security
sandbox for arbitrary trusted in-process plugin code.

**Native build, Roslyn, smoke, negative, E2E, CoreConsumer and CLI results are
NOT_EXECUTED pending an actual .NET SDK.** This review does not mark any
acceptance criterion DONE and does not imply `QUALITY_GATE=PASS`.
