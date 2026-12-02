# RUN000021 — host boundary scale, clock progress, runtime correlation

Status: **source changes authored; native build/tests NOT_EXECUTED**.

- CommandRegistry retains transactional install/replace/remove and session leases.
  New cap (4096) and one-pass ID/version indexes bound batch work and reject
  overflow before mutation. Public descriptors validate metadata length and
  strict Unicode; no new dependencies or dynamic plugin loading.
- ExpressionEvaluator owns virtual-clock polling safety; a frozen clock
  cannot consume unbounded polling cycles. Existing runtime cancellation and
  real-time budget remain the outer interruption authority.
- MacroRunResult owns immutable per-attempt diagnostic correlation; Runtime
  attaches RunId to all normal results, including early denials and cancellation.
  No source text, arguments or host exception messages are added to diagnostics.
- Test ownership: RegistryScaleAndRunDiagnosticsTests and WaitUntilClockSafetyTests;
  independent CoreConsumer and CLI gates extended, no Automation dependency in Core.
- No handwritten production source >800 lines. Build, Roslyn analyzers,
  dotnet format and new native tests require a real .NET SDK, not available here.
- No acceptance IDs promoted without native evidence. GitHub main has a separate
  history; no force push, no unverified fast-forward or CI spending.
