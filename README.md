# MiniMacro 2 — independent library (engineering development)

## Version contract

The current next-stage source candidate is package/file version **1.2.0**.
`Directory.Build.props` is the single source for package and file version
metadata. This candidate is **not native-verified yet** because current GitHub
Actions jobs are failing before any runner step starts. CLR `AssemblyVersion`
remains **1.0.0.0** so existing .NET Framework 4.8 hosts do not acquire a new
assembly-binding identity. Package version remains independent from the
MiniMacro2 language/engine routing contract (**2.0** / stored marker `2`) and
from provider protocol versions.

**Last native-verified baseline:** package/file **1.1.0** at exact
source SHA `a3bcace07f512b37c98f3fc983022c577a91cdf4`. Linux GitHub Actions
run `45958252939` on .NET SDK 8.0.428 completed with build 0 warnings /
0 errors, Smoke **1435 PASS / 0 FAIL**, CoreConsumer PASS, CLI PASS,
documentation audit 109/109 and native Roslyn/format quality gates PASS.
Windows run `45958253013` built and executed the direct **.NET Framework
4.8** consumer with 0 warnings / 0 errors and emitted both
`NET48_CONSUMER_PASS` and `NET48_WINDOWS_ACCEPTANCE_PASS`. Product
assemblies remain `netstandard2.0`; stable CLR `AssemblyVersion` remains
1.0.0.0. FastFingers3 source was not changed.

## Components

- `MiniMacro2.Core` (`netstandard2.0`): lexer, parser, binder, interpreter,
  immutable command catalog and public provider registration API. No dependency
  on Automation, FastFingers, Windows UI or any plugin loader.
- `MiniMacro2.Automation` (`netstandard2.0`): removable command pack, with basic
  key/click/rule/OCR and optional input, screen/window and screen-rule extensions.
- `MiniMacro2.Storage` (`netstandard2.0`): optional host-controlled files,
  bounded JSON and persistent-value provider; Core has no filesystem dependency.
- `MiniMacro2.Coordination` (`netstandard2.0`): optional host-owned scoped
  FIFO messages and manual-reset signals; no process-global bus or Windows dependency.
- `MiniMacro2.Cli` (`net8.0`): headless core script runner.
- `MiniMacro2.Smoke` (`net8.0`): executable positive/negative mock scenarios.
- `MiniMacro2.CoreConsumer` (`net8.0`): **independent C# consumer** referencing
  only Core, registering its own `audio_play` action and `audio_ready` predicate.
- `MiniMacro2.Net48Consumer` (`net48`, Windows acceptance only): direct
  .NET Framework 4.8 consumer of Core, Automation, Storage, Coordination and Compatibility.
  It is intentionally outside the portable Linux solution build.

## .NET Framework 4.8 compatibility gate

Product assemblies remain `netstandard2.0`. The Windows-only
`tests/MiniMacro2.Net48Consumer` project targets **net48** directly and
verifies real CLR loading plus public compiler/runtime execution. Its exact-SHA
acceptance covers package/assembly metadata, language-engine routing,
Automation and extension descriptors, editor metadata, arrays, dictionaries,
compound assignment, math/string/regex functions, JSON and scoped shared data.

The path-filtered `.github/workflows/windows-net48.yml` job is separate from
the full Linux regression suite. It does not add Windows dependencies to Core
and does not alter the product target frameworks.

## Legacy witness verification (passive, no FastFingers loading)

A host can save immutable, fingerprinted callback traces and compare them against
real modern mock/host runs without rewriting original XML or exposing event
values in diagnostics. See [legacy trace witness contract](docs/55_LEGACY_TRACE_WITNESS_VERIFICATION.md).
Historical capture provenance and native legacy side-by-side loading remain
unverified; synthetic trace parity is **not** legacy compatibility evidence.

## Native quality gates (requires .NET 8 SDK)

The full-solution Roslyn analyzer, warning-as-error and read-only whitespace
checks are part of the Linux CI after positive/negative Smoke, CoreConsumer
and CLI. See [native quality and evidence gate](docs/53_NATIVE_QUALITY_AND_TRUST_GATE.md).

## Headless verification (requires .NET 8 SDK)

```sh
dotnet build src/MiniMacro2.Core/MiniMacro2.Core.csproj -c Release
dotnet build src/MiniMacro2.Automation/MiniMacro2.Automation.csproj -c Release
dotnet build src/MiniMacro2.Coordination/MiniMacro2.Coordination.csproj -c Release
dotnet build src/MiniMacro2.Storage/MiniMacro2.Storage.csproj -c Release
dotnet run --project tests/MiniMacro2.Smoke/MiniMacro2.Smoke.csproj -c Release
dotnet run --project tests/MiniMacro2.CoreConsumer/MiniMacro2.CoreConsumer.csproj -c Release
dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release -- examples/hello.mm2
dotnet format whitespace src/MiniMacro2.Core/MiniMacro2.Core.csproj --verify-no-changes
python tools/check_static.py
```

These are **instructions**, not evidence that the commands ran in this environment.

## Provider lifecycle and safety

A host registers descriptors with stable provider ID/version and command ID,
argument/result kinds, capabilities, effects and async callbacks. Duplicate
names and provider-version mixing are rejected. A compiler snapshot is bound to
its exact registry fingerprint; later incompatible changes prevent execution.
Before the first script action, Core checks declared host capabilities and any
required cleanup contract. A provider cannot be unloaded during an active
session. Host exceptions become controlled faults with source span, safe
provider/command identity and procedure stack. Held input is released through
an optional per-session `IExecutionCleanup` host implementation; commands
requiring cleanup are unavailable without it.

Syntax editors and Core-only consumers can use [full AST statement/declaration
ranges and exact duration semantics](docs/19_SYNTAX_SOURCE_RANGES_AND_DURATION_PRECISION.md).
Both compiler input forms use [strict Unicode source validation and located
encoding errors](docs/25_STRICT_SOURCE_ENCODING_PARITY.md). New checks are
source-authored only until native .NET execution confirms the exact SHA.

Host owners can use `HostSessionAdmissionGate.ShutdownAsync` to close a host
permanently and await active leases and queued waiters before device disposal;
see [host FIFO admission and shutdown](docs/23_HOST_SCOPED_ASYNC_ADMISSION.md).
The same public Core gate supports reversible exclusive maintenance with
`BeginMaintenanceAsync`; `Snapshot().IsInMaintenance` and `IsShutdown` are
observations, not quiescence proofs. Await the maintenance lease or shutdown
operation before physically reconfiguring a host.

See [implementation API guide](docs/IMPLEMENTATION_GUIDE.md),
[language diagnostics reference](docs/DIAGNOSTIC_REFERENCE.md), and normative
[plugin command user supplement](docs/12_PLUGIN_COMMANDS_USER_GUIDE_v1.3.md).

## Known incomplete acceptance

The canonical 76-ID acceptance ledger is synchronized from the owner's accepted
Library matrix: **75 DONE / 1 BLOCKED**. `HOST-03` remains DONE from the
owner's physical two-monitor mixed-DPI evidence. A Git comparison from that
accepted SHA to the current extension SHA shows no changes to
`WindowsPhysical*`, `MacroExt*`, `PhysicalCursor*` or the DPI acceptance
tool; the later language-extension work did not silently replace the accepted
physical-input implementation.

The only blocked legacy governance row is `OPS-08`: it requires disabling the
agent's own scheduler by an actual automation ID. No agent-owned ChatGPT
automation exists for this project; the owner operates an external ChatCycle
runner. This is not missing lexer/parser/runtime/API functionality, and no
foreign or owner-controlled scheduler is modified from this repository.

## Execution resource budgets

The Core enforces strict, configurable downward-only step, elapsed-time, UTF-8 string-size and log-rate limits. See [runtime resource limits](docs/RESOURCE_LIMITS.md) and the mock E2E safety tests.

## Provider lifecycle and source bytes (RUN000010)

Host applications can install a complete plugin command pack atomically with
`CommandRegistry.RegisterProvider(...)`, and replace it atomically (after active
sessions end) with `ReplaceProvider(...)`. Compiled programs must be recompiled
after a successful catalog mutation. `MacroCompiler.CompileUtf8(byte[], registry)`
validates raw UTF-8, including malformed-byte diagnostics and an optional BOM.
See `docs/IMPLEMENTATION_GUIDE.md` and the standalone mock E2E tests.

### Expression diagnostics and unit-return contract

Expressions expose `Span` (precise operator/name diagnostic anchor) and `Extent`
(full UTF-16 source range, including grouping parentheses). Side-effect-only
procedures are called with `run`; using a definitely valueless procedure in an
expression is a compile error (`MM2-E-NOVALUE`). Conditional fallthrough is
checked at runtime. See `docs/DIAGNOSTIC_REFERENCE.md`.


## Compiler complexity guards (RUN000018, unverified native code)

In addition to the 4 MiB UTF-8 source cap, the compiler bounds token count,
lexical/parser diagnostic volume and syntax recursion depth. Resource-exhausted
source is rejected before execution. See `docs/DIAGNOSTIC_REFERENCE.md` for
stable error codes, CLI exit statuses and exact limits. Tests for these guards
are authored in `CompilerResourceLimitTests.cs` and the headless CI script;
they remain **NOT_EXECUTED** until a native .NET run on the exact SHA.

## RUN000021 host boundary hardening (source only; native tests pending)

Large third-party command catalogs now have a public 4096-export cap,
bounded descriptor metadata, transactional overflow rejection, linear-time
stable-ID validation, and locale-invariant contract fingerprints. The
interpreter detects a stalled virtual clock during `waituntil` polling and
adds a unique `RunId` to every `MacroRuntime` result and CLI status line.
Positive/negative mock-host, large-catalog, CoreConsumer and CLI regressions
are authored; they remain **NOT_EXECUTED** without a real .NET SDK. This is
not a validated release or a new acceptance PASS.


### RUN000023 — bounded external host operations (source, native pending)

The public `MacroRuntime.RunAsync` adds optional `maxHostOperations` (default
10,000) and `maxRequestedWait` (default 10 minutes). Built-in host I/O and
plugin callbacks share an effect quota; all requested waits share a separate
cumulative duration quota. Both reject the *next* external call before any
side effect and return located `BudgetExceeded` diagnostics. The CLI accepts
`--max-host-ops=N` and `--max-wait-ms=N` with strict validation. The
independent Core consumer and mock/CLI positive and negative regressions are
included. **No new .NET build/test PASS is claimed without actual execution.**

## RUN000024: опциональная трассировка и счётчики выполнения (UNTESTED)

`MacroRuntime.RunAsync(..., captureTrace: true)` возвращает ограниченную безопасную трассировку; `MacroRunResult.Usage` доступен и без трассировки. CLI поддерживает `--trace`. См. [руководство наблюдаемости](docs/15_RUNTIME_OBSERVABILITY.md). Новые сценарии требуют нативной проверки .NET, статус NOT_EXECUTED до фактического прогона.

**Runtime host isolation (RUN000025 source, pending native verification):**
Automation descriptors are now host-bound: registration selects the exported
command set, while callbacks target the `IExecutionHost` supplied for each
run, not a registration-time service instance. Missing host interfaces are
rejected before effects (`MM2-E-HOST-CONTRACT`). Independent providers can use
the new three-argument host-bound descriptor overload; the original
host-independent two-argument callback remains available for compatibility.
See `docs/IMPLEMENTATION_GUIDE.md` and `HostBoundInvocationTests`.

## MacroExt-shaped standalone event adapter (RUN000026, source only)

The optional `MiniMacro2.Automation.MacroExtEventHost` translates a documented
subset of legacy event callbacks into host-bound Automation actions, with
capability preflight, cancellation and held-key cleanup. It has no dependency
on the old MiniMacro or FastFingers assemblies. See
[the standalone event adapter guide](docs/16_MACROEXT_EVENT_ADAPTER.md).
Mock E2E tests are authored but **NOT_EXECUTED** until native .NET verification.

## RUN000027: exclusive physical-host execution lease (source only)

Core now supports optional `IExecutionSessionLease` to reject overlapping
sessions on the same physical host before any capability query or effect.
The lease covers cancellation, failure and cleanup. `MacroExtEventHost`
implements it and quarantines uncertain held-key state until explicit
successful cleanup. Existing hosts are unaffected. Mock positive/negative,
concurrency and independent CoreConsumer checks are authored but
**NOT_EXECUTED** pending native .NET compilation. See the host adapter guide.

## Live lexical memory quota (RUN000028 source; not yet native-validated)

Core now reserves a bounded number of simultaneously live local bindings
(default 4096) and UTF-8 string bytes retained in those bindings (default 8 MiB),
releasing them on block/procedure exit and atomically updating them on assignment.
The public `RunAsync` optional arguments are `maxLiveBindings` and
`maxLiveStringBytes`; the CLI equivalents are `--max-live-bindings` and
`--max-live-bytes`. Exceeding either produces `MM2-E-MEMORY-BUDGET` before
later effects. `Usage.PeakLiveBindings` and `Usage.PeakLiveStringBytes` provide
value-free per-run counters. This is not a process memory sandbox; see
`docs/RESOURCE_LIMITS.md`. Native SDK validation remains NOT_EXECUTED.

### Atomic plugin catalog reload (new P1 source; native tests pending)

A host can use `CommandRegistry.ReplaceCatalog` to install/upgrade/unload a
complete set of provider batches atomically, or `RemoveProviders` for strict
multi-provider unload. `AutomationProvider.CreateDescriptors()` supplies the
built-in Automation batch for a full reload without capturing a host. This is
independent of FastFingers and does not load plugin DLLs. See
`docs/12_PLUGIN_COMMANDS_USER_GUIDE_v1.3.md`; compiled smoke/consumer validation
of these additions remains **NOT_EXECUTED** until a .NET SDK runner is available.

**Optimistic plugin catalog changes (source implementation, native validation pending):**
Core exposes `CommandCatalog.Revision`, `ProviderCatalogChanges` and
`CommandRegistry.TryApplyChanges` / `TryReplaceCatalog` so independent hosts can
atomically reconcile multiple providers without overwriting newer callback
registrations. Revision tokens are process-local, not security credentials.

## RUN000034 — host-owned quiescent provider maintenance (source, native pending)

`CommandRegistry.BeginMaintenanceAsync(token)` closes new-run admission and waits
for existing Core sessions to release their provider callbacks. The exclusive
`CommandCatalogMaintenance` lease offers optimistic mixed transactions, planned
commits and complete atomic catalog replacement, including an explicit empty
unload. A cancelled wait reopens admission without changing the catalog;
`MacroRuntime` reports `MM2-E-CATALOG-MAINTENANCE` for rejected new runs.
The independent CoreConsumer and eight additional positive/negative mock
scenarios exercise this lifecycle. See [safe maintenance guide](docs/18_SAFE_PROVIDER_MAINTENANCE.md).
**Native .NET tests and final CI for this exact SHA have not run.**

## UTF-8 source diagnostics and parser reuse

`MacroCompiler.CompileUtf8` rejects malformed UTF-8 before producing any runnable
program. `MM2-E-SOURCE-ENCODING` now reports the first undecodable sequence's
source line/column rather than always reporting line 1, column 1. Source
positions use UTF-16 offsets, count CRLF as one newline, and preserve a leading
BOM in the offset, consistent with `Lexer` token spans. No invalid source is
partially executed. A `ScriptParser` instance also returns the same frozen
`ParseResult` on repeated `Parse()` calls; create a new parser for new tokens.
These guarantees have separate positive and negative executable smoke cases.

## Conservative reachable-return validation

A procedure used in an expression must have at least one *reachable* value
return. Returns after unconditional `return`, or after an `if`/`else` whose
both paths terminate, are not counted. Conditional and loop paths are still
conservatively evaluated without executing user expressions. Procedures whose
value return may be skipped can still fault `MM2-E-NOVALUE` at runtime; `run`
continues to support procedures that return no value.

## Literal flow and capability admission (RUN000037 source)

Core now uses side-effect-free literal control-flow facts consistently for
preflight capability requirements, return-path detection and static type joins.
Unreachable commands still require valid syntax and registration at compile time.
See [flow and preflight contract](docs/20_STATIC_FLOW_PREFLIGHT.md).
**Native tests for this source SHA are pending; do not infer a PASS from authored tests.**

### Multiple permissions per plugin command

A provider may supply `additionalCapabilities` to `CommandDescriptor` while preserving the legacy `Capability` argument. Core performs **conjunctive** admission before effects and rechecks permissions immediately before invoking the command. Host/editor catalogs expose the complete immutable set; a changed capability contract changes the fingerprint. See [`docs/21_MULTI_CAPABILITY_CONTRACT.md`](docs/21_MULTI_CAPABILITY_CONTRACT.md).

## Cooperative provider shutdown (source, native acceptance pending)

The optional `CommandRegistry.BeginMaintenanceAndCancelAsync(token)` closes new
run admission, cooperatively cancels active sessions on that registry, and
returns a catalog update lease only after callbacks and host cleanup drain.
Cancellation requests are dispatched asynchronously across active sessions:
a blocked host cancellation registration cannot starve unrelated sessions or
authorize premature unload. Cancelling the maintenance wait never grants a
provider update lease. See the headless fan-out regression tests.
The existing `BeginMaintenanceAsync` remains wait-only. See
[cooperative shutdown guide](docs/22_COOPERATIVE_PROVIDER_MAINTENANCE_CANCELLATION.md)
for host responsibilities, cancellation/fault precedence, unsafe-cleanup
quarantine, explicit host recovery and limitations.
No native .NET test result is claimed for this source-only update.

## Host recovery after failed cleanup

If a host cleanup or session-lease release fails, the registry rejects both
provider mutation and **new execution** until the embedding host verifies
physical resource recovery and calls `AcknowledgeCleanupRecovery()` with no
active sessions. The runtime reports `MM2-E-HOST-RECOVERY` without touching the
host. A thrown cancellation callback now quarantines the registry even if a
maintenance waiter has already cancelled, and overlapping cancellation
requests cannot shorten the callback drain lifetime. Maintenance also waits
for synchronous cancellation callbacks to drain.
See `docs/22_COOPERATIVE_PROVIDER_MAINTENANCE_CANCELLATION.md`. These changes
require native .NET tests before being accepted as verified.

## RUN000047 — host lease safety and per-run operation accounting (source only)

A throwing `IExecutionSessionLease.TryAcquireSession()` now quarantines the
registry until the host acknowledges verified physical recovery; a normal
busy/null lease does not. Public `MacroRunResult.Usage` now separates reserved
and completed host operations and reports action/function/wait/log attempt
counts. Independent CoreConsumer, positive/negative Smoke, and CLI checks are
authored. See [diagnostics](docs/DIAGNOSTIC_REFERENCE.md) and
[observability](docs/15_RUNTIME_OBSERVABILITY.md).

**Exact-SHA validation note (2026-10-15):** the latest verified remote
CI `38703037923` checked published SHA `737b69ff...` and failed (748 Smoke
PASS, 4 FAIL). Source fixes for those failures exist in the later immutable
Library lineage but are **not CI-validated**. RUN000057's declaration and
preflight-cache changes likewise require an actual .NET build/test on their
own SHA. The library remains **not a release**, historical acceptance **9/76**.

## RUN000048 — registry concurrency and named runtime options (source, native pending)

`CommandRegistry(maxConcurrentSessions: N)` caps simultaneous **session leases** (default 128, maximum configurable 4096); capacity refusal is a controlled `MM2-E-SESSION-LIMIT` result before host effects. `MacroExecutionOptions` and `MacroRuntime.RunWithOptionsAsync(...)` group existing downward-only limits, trace and entry selection without breaking `RunAsync`. See [the lifecycle and API guide](docs/20_CONCURRENT_SESSION_ADMISSION_AND_RUN_OPTIONS.md). Positive/negative Smoke and independent CoreConsumer tests have been authored but **not natively executed on this SHA**. Overall gate stays OPEN.

## RUN000051 — opt-in host-scoped asynchronous FIFO admission (source, native pending)

Independent Core hosts can implement `IAsyncExecutionSessionLease` and use
`HostSessionAdmissionGate` to bound active physical-host leases and FIFO waiters.
`MacroExecutionOptions.WaitForHostCapacity` enables cancellation-cooperative
host waiting, with optional independent `MaxHostAdmissionWait`, redacted
runtime diagnostics and opt-in trace. Legacy `RunAsync` stays immediate.
See [host async admission guide](docs/23_HOST_SCOPED_ASYNC_ADMISSION.md).
Smoke and CoreConsumer regression cases are authored, **not .NET-executed**;
this does not change historical 9/76 acceptance or project-completion status.

### Late async host admission cancellation (RUN000053)

When an external host returns a lease or null after cancellation, maintenance
interruption, or the total runtime deadline, Core discards the late result and
releases a late lease before any macro effects. A failed release requires
explicit cleanup recovery. See `docs/23_HOST_SCOPED_ASYNC_ADMISSION.md`.
Native SDK verification is pending; static/source tests are not compiled PASS.

## Reversible host-wide maintenance (RUN000054, unverified native source)

Physical hosts shared across registries can pause their own FIFO admission,
reject queued callers and await all existing host leases without permanently
closing the host:

```csharp
using (var pause = await hostGate.BeginMaintenanceAsync(token))
{
    // Exclusive host window: no active or queued gate-owned leases.
    // Owner performs bounded, independently safe physical maintenance here.
}
```

`HostSessionGateMaintenance` is a public Core-only disposable lease. Its release
resumes host admission, whereas a concurrent `ShutdownAsync` always stays
terminal. A cancelled maintenance request safely resumes when no permanent
shutdown has occurred. Host owners must still arrange cancellation or normal
completion of active physical callbacks; this API does not forcibly terminate
them. See [host FIFO and maintenance API](docs/23_HOST_SCOPED_ASYNC_ADMISSION.md).
The authored positive, negative, concurrency and independent CoreConsumer
scenarios are **NOT_EXECUTED** until a native .NET 8 run on this exact SHA.

### RUN000056: merged host FIFO cancellation and snapshot-contract regressions

The earlier RUN000054 `HostSessionAdmissionSnapshot` constructor omitted its
`isInMaintenance` parameter and therefore could not compile. The parameter
was fixed in the canonical RUN000055. RUN000056 adds a source-contract guard plus positive,
negative and concurrent Smoke/CoreConsumer regression tests have been added.
The changed C# requires actual .NET compilation: a static PASS is not build PASS.

### RUN000057: compiled entry indexing and preflight caching (native validation pending)

Core now indexes declarations once per compiled program rather than scanning
all procedures on every call. A lock-protected, entry-specific preflight plan
cache reuses transitive command metadata for repeated/concurrent runs. Cached
plans **never** store host permission decisions: each execution rechecks the
actual host and the registry's generation before any effects. Implicit-script
requirements remain separate from named macros; unknown entry strings cannot
inflate the cache. Smoke and independent CoreConsumer regression cases are
source-authored but **NOT_EXECUTED** without an actual .NET SDK. See
[`docs/24_COMPILED_ENTRY_INDEX_AND_PREFLIGHT_CACHE.md`](docs/24_COMPILED_ENTRY_INDEX_AND_PREFLIGHT_CACHE.md).

### RUN000065: coordinated MacroExt provider update (native verification pending)

`MacroExtProviderUpdate.BeginAndCancelAsync(registry, host)` closes registry
admission, cooperatively cancels and drains runtime sessions, then pauses
physical host admission before permitting an atomic provider catalog update.
`BeginAsync` waits for normal completion without cancelling. Unsafe held input,
failed cancellation or cancelled maintenance refuses the update; both gates
are restored without granting unload permission. Direct keyboard/text/mouse
input cannot bypass a paused physical host. See
[`docs/28_MACROEXT_PROVIDER_UPDATE.md`](docs/28_MACROEXT_PROVIDER_UPDATE.md).
The new positive/negative/E2E tests are authored but **NOT_EXECUTED** until
this exact tree has been compiled and tested with a real .NET SDK.

## Terminal host and registry shutdown (RUN000068; native validation pending)

Core now exposes permanent `CommandRegistry.ShutdownAsync()` and
`ShutdownAndCancelAsync()` with FIFO wake-up, callback/cleanup drain,
terminal admission diagnostics and independent CoreConsumer checks.
`MacroExtEventHost.ShutdownAsync()` and coordinated `MacroExtProviderShutdown`
add direct callback and physical input
quiescence, requiring input recovery before provider unload.
See [the terminal shutdown contract](docs/26_TERMINAL_PROVIDER_SHUTDOWN.md).
All new native Smoke/consumer tests remain **NOT_EXECUTED** until an SDK run.

**Terminal provider recovery:** successful session drain alone is not unload
permission when cleanup failed. Terminal shutdown refuses unsafe cleanup with
`HostRecoveryRequiredException`; the owner must verify physical recovery,
call `AcknowledgeTerminalCleanupRecovery()`, then retry shutdown. See
[provider shutdown](docs/26_TERMINAL_PROVIDER_SHUTDOWN.md).

### Shutdown versus provider maintenance (RUN000070 source, native acceptance pending)

Terminal registry shutdown and physical-host shutdown both wait for **all**
active session leases, queued requests **and exclusive provider update leases**.
An idle session counter alone never certifies provider unload. Complete any
active `CommandCatalogMaintenance`, `HostSessionGateMaintenance` or coordinated
`MacroExtProviderUpdate` work and dispose the lease before awaiting shutdown;
terminal closure still immediately blocks new callbacks and catalog writes.
See [terminal provider shutdown](docs/26_TERMINAL_PROVIDER_SHUTDOWN.md).

### Lifecycle regression coverage (pending native verification)

Provider shutdown regression cases now cover terminal closure arriving while
`MacroExtProviderUpdate` is still acquiring its physical-host lease, concurrent
catalog/physical maintenance drain, cancelled shutdown observers and negative
compiled-program execution after closure. A stuck Smoke case reports a named
failure within 25 seconds rather than exhausting the shared Actions quota.
These are authored tests, **not** a claim that the current SHA passed .NET CI.

### Consistent provider lifecycle identifiers

All Core registration, replacement, removal and optimistic version-guard APIs
validate stable provider IDs and versions to the same length, Unicode and
control-character constraints as command registration. See
[`docs/30_PROVIDER_IDENTITY_LIFECYCLE.md`](docs/30_PROVIDER_IDENTITY_LIFECYCLE.md)
for contract details and Core-only integration test coverage.

Provider catalogs are cached per immutable revision, avoiding repeated SHA-256 work on every execution. See [revision-scoped catalog snapshots](docs/31_CATALOG_SNAPSHOT_CACHE.md).

Waituntil deadline semantics and mock E2E coverage: [deadline and callback boundary](docs/32_WAITUNTIL_DEADLINE_BOUNDARY.md).


Plugin descriptor metadata is defensively copied from bounded indexed
`IReadOnlyList` inputs at construction; changing an external list or exposing
a divergent enumerator cannot alter the validated command signature or
permission preflight. See `docs/12_PLUGIN_COMMANDS_USER_GUIDE_v1.3.md`.

### Public entry argument snapshots (RUN000077 source; native verification pending)

When a host calls `MacroRuntime.RunAsync` or `RunWithOptionsAsync`, Core
reads **at most 16** entry values using `IReadOnlyList` indexing, not the
application-supplied enumerator. Bad counts and throwing indexers produce a
redacted `MM2-E-ENTRY-ARGS` result before host admission or effects; a
pre-cancelled attempt does not touch the collection. The execution retains
its own snapshot when the caller later changes arguments or options. See
[the boundary contract](docs/33_PUBLIC_ENTRY_ARGUMENT_SNAPSHOT.md) and the
independent CoreConsumer and Smoke regressions. The new tests have not yet
been run with a native .NET SDK on this SHA.

### Registry session admission decomposition (RUN000081 source; native verification pending)

The registry's bounded FIFO admission, cancellation-safe queue reclamation,
immediate refusal accounting and wake-signaling are owned by an internal
`RegistryExecutionAdmission` component. Provider authorization, catalog
revisions, maintenance and terminal shutdown remain in `CommandRegistry`.
A short maintenance window must not leave a completed queue notification in
place when the session limit is still full; the waiter rearms the signal
instead of spinning. [Admission invariants](docs/35_REGISTRY_EXECUTION_ADMISSION_POLICY.md)
are covered by dedicated in-memory Smoke and independent CoreConsumer
regressions, still requiring native .NET execution for PASS.

### Provider metadata collection safety (RUN000087)

Host/plugin `IReadOnlyList` metadata and `IEnumerable` provider transactions are now
bounded and captured before validation or catalog mutation. Errors raised by a
provider-owned `Count`, indexer or enumerator are reported as safe, parameter-named
`ArgumentException`s; no provider callback is installed on a rejected transaction.
See [collection boundary contract](docs/42_ADVERSARIAL_PROVIDER_COLLECTION_BOUNDARIES.md)
and the Core-only consumer regression. The host still owns plugin trust and unload.

## Host capability and interface integrity (RUN000088)

Provider and host-advertised capability identifiers now share strict Unicode,
length and character validation. Duplicate host advertisements are rejected
instead of silently deduplicated. Every protected plugin invocation rechecks
a bounded host snapshot, including after preflight. Open generic
`requiredHostInterface` declarations are rejected at registration. See
[the host capability contract](docs/43_HOST_CAPABILITY_AND_INTERFACE_INTEGRITY.md)
for limits, cancellation behavior, error codes and mock consumer tests.

## Lexical conformance and safe diagnostics (RUN000089)

Unknown duration suffixes are consumed without echoing arbitrarily long hostile
text, and unsupported characters use printable `U+XXXX` diagnostics rather than
raw control bytes. Valid duration units and the grammar are unchanged. New
positive/negative tests cover duration precision, comments, identifiers,
source spans, multiline expressions, and CLI exit codes without external effects;
an independent CoreConsumer exercises the public Lexer and compilation APIs.
See [lexical boundary and acceptance evidence](docs/44_LEXICAL_CONFORMANCE_AND_DIAGNOSTIC_BOUNDARIES.md).

## Parser acceptance matrix

See [docs/45_PARSER_MATRIX_CONFORMANCE.md](docs/45_PARSER_MATRIX_CONFORMANCE.md) for PAR-01–PAR-12 positive/negative, CoreConsumer and CLI gates. These tests require actual .NET CI execution before acceptance DONE can be credited.

## SEM-01..SEM-12 acceptance (RUN000091)

The standalone language semantic acceptance matrix (lexical scope, strict types,
finite arithmetic, positional parameters, single-evaluation arguments,
versioned catalog binding and recursion bounds) has executable Smoke,
independent CoreConsumer and CLI fixtures; see
[docs/46_SEMANTIC_MATRIX_CONFORMANCE.md](docs/46_SEMANTIC_MATRIX_CONFORMANCE.md).
Their status is determined by native CI evidence for the exact published SHA.

## RUN000092 execution acceptance

The execution matrix for `EXE-01..05` and `EXE-08..12` exercises exact
Automation trace order, named entries, deterministic seeded mock replay,
nested cancellation and plugin unload protection, combined time/step/host/
memory budgets, diagnostic redaction, concurrent session isolation and
key cleanup after errors. See `docs/47_EXECUTION_MATRIX_CONFORMANCE.md`.

### Headless physical-coordinate and host-contract conformance (RUN000093)

The optional `MacroExtEventHost(maxPendingSessions, PhysicalPixelBounds?)`
accepts application-declared **physical virtual-desktop pixel bounds**, including
negative multi-monitor origins, and rejects out-of-bounds move/click/pixel
before callbacks. No real monitor or DPI value is inferred. The application
must convert logical DPI coordinates itself. For contracts, scenarios and
limitations see [host matrix and coordinate boundary](docs/48_HOST_MATRIX_PHYSICAL_DESKTOP_CONTRACT.md).

## Legacy document isolation and opt-in migration (RUN000094)

The independent `MiniMacro2.Compatibility` assembly provides a fail-closed engine
router, byte-preserved historic XML envelope, host-owned Legacy/Modern dispatch
and explicitly approved, tiny-subset migration reviews. It does **not** import
FastFingers, run the old engine, or claim complete behavior/trace equivalence.
See [legacy routing and migration boundaries](docs/49_LEGACY_ENGINE_ROUTING_AND_MIGRATION_GATES.md).
Stored `.xml` cannot be interpreted as a v2 script by the standalone CLI.

## Stable external command ID source-refactoring (RUN000095)

[Atomic stable-ID rename API](docs/50_STABLE_COMMAND_RENAME_ATOMIC_REFACTOR.md)
provides `ExternalCommandRenamer.Propose` in standalone Core. A host supplies
old and staged new registries with matching stable provider/command IDs. The
helper walks compiled AST callsites (never a global text replacement), protects
string/comment bytes, validates the unchanged provider contract, recompiles
against the new immutable catalog, and returns a source candidate only on full
success. No file, registry, or application plugin is changed automatically.
The application remains responsible for source/catalog persistence and editor
undo; `CMP-07` can be counted only after the exact CI SHA passes.

## Executable documentation assurance (RUN000096)

Use [one-command quickstart, mock-host cookbook, plugin example, negative
fixtures, and evidence limits](docs/51_EXECUTABLE_DOCUMENTATION_GATE.md).
`python3 tools/check_documentation.py` compares every currently emitted literal
`MM2-E-*` diagnostic code against the documented code index, checks example
files and links, and runs as part of the Linux CI. The smoke suite executes the
committed example sources through real Core/Automation with a recording host;
no desktop input is sent. The CLI independently checks exits for valid and
invalid examples.

### Complete executable syntax and headless gates

See [`docs/52_COMPLETE_GRAMMAR_MATRIX.md`](docs/52_COMPLETE_GRAMMAR_MATRIX.md) for every
AST statement/expression and precedence, verified against the compiler by
`GrammarCompletenessTests`. Headless authorization checks are executed by
`HeadlessPolicyAcceptanceTests`; no CI run requests interactive permission.

- [Physical monitor layout and DPI unit admission](docs/54_MULTIMONITOR_DPI_UNIT_ADMISSION.md) (headless safeguards; native Windows verification remains open).

- [Native Windows physical DPI provenance and fail-closed multi-monitor capture](docs/55_WINDOWS_PHYSICAL_DPI_PROVENANCE.md) (optional host API; native Windows hardware proof not yet executed).

Real owner-supplied .NET Framework 4.8 DLL side-by-side callback acceptance (Windows-only): [docs/56_REAL_LEGACY_WINDOWS_INTEROP_ACCEPTANCE.md](docs/56_REAL_LEGACY_WINDOWS_INTEROP_ACCEPTANCE.md). The Windows CI is path-filtered and only runs when the dedicated interop fixture changes; the Core library remains portable.


## Language/editor integration

Editor help and autocomplete should consume the public callback-free
`LanguageEditorCatalog` instead of maintaining a second hard-coded language
list. Bundled providers attach exact syntax/insertion/example metadata through
`CommandDescriptor.WithEditorMetadata`; older third-party descriptors still
appear through a safe generic fallback.

- [Editor metadata and autocomplete contract](docs/59_EDITOR_METADATA_AUTOCOMPLETE.md)
- [FastFingers3 integration guide](docs/60_FASTFINGERS3_INTEGRATION_GUIDE.md)


### Next-stage universal automation features

The current development stage extends MiniMacro2 with event-driven inter-macro
coordination, atomic Shared Data snapshot/change waiting, value type inspection,
signed 32-bit bit functions and advanced host-scoped Storage operations.
`MiniMacro2.Coordination` is an optional `netstandard2.0` assembly; it has no
Windows/FastFingers dependency and no process-global message bus.

Design and acceptance status are tracked in
`Engineering/NEXT_STAGE_ANALYSIS.md` and
`Engineering/NEXT_STAGE_TASK_REGISTER.csv`. Authored source/tests are not
accepted as PASS until the exact implementation SHA receives native CI
evidence.
