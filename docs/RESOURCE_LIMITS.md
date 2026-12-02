# MiniMacro2 — runtime resource limits (headless Core)

`MacroRuntime.RunAsync` accepts optional **stricter** per-execution limits while retaining the old positional arguments:

```csharp
var result = await new MacroRuntime().RunAsync(
    program, registry, host, cancellationToken: cancel.Token,
    stepLimit: 200_000, maxDuration: TimeSpan.FromSeconds(30),
    maxStringBytes: 65_536, maxLogEventsPerMinute: 100);
```

Defaults: 1,000,000 steps; 10 minutes of real elapsed (monotonic timer) time; 1,048,576 UTF-8 bytes per runtime string; 1,000 `log` events per strict sliding 60-second window. Compiler rejects input larger than 4 MiB UTF-8 before tokenization. The 64-frame call-depth guard and `waituntil` minimum polling interval of 10 ms remain in force. A caller may lower the optional limits but not raise them above defaults.

`BudgetExceeded` is distinct from `Cancelled` and `Faulted`. Codes include `MM2-E-BUDGET` (steps), `MM2-E-TIME-BUDGET` (elapsed time), `MM2-E-STRING-BUDGET` (strings and host-returned strings), and `MM2-E-LOG-BUDGET` (rate). `MM2-E-SOURCE-BUDGET` is a compiler diagnostic. `MM2-E-HOST-RESULT` denotes a null provider result with safe provider/command identity. No host exception's private message is exposed by these errors.

A deadline sends a cooperative cancellation signal to waits, commands and functions. An external plugin that deliberately ignores its cancellation token cannot be forcibly interrupted by Core; its host must isolate and control such code. Cleanup of held input resources is always attempted on post-start exit (including cancellation and time-budget expiration), using the host's `IExecutionCleanup` contract. Budget checks happen before each engine step, before log events, and at values and host result boundaries. String concatenation is checked *before* allocation. These are application-level limits, not a secure process memory sandbox or hard OS memory quota. Hosts remain responsible for provider permissions, IO rate limits, and plugin isolation.

The independent Core consumer needs no Automation or FastFingers reference for these safeguards. Mock positive/negative coverage is in `RuntimeSafetyTests.cs` and `RuntimeBudgetTests.cs`.

## Live lexical memory budget (RUN000028 source; native validation pending)

`MacroRuntime.RunAsync` additionally accepts optional downward-only `maxLiveBindings`
(default **4096**) and `maxLiveStringBytes` (default **8,388,608 UTF-8 bytes**).
Unlike the existing `maxStringBytes` limit, which applies to **one** string value,
these quotas apply to all simultaneously retained local variables, procedure
parameters, loop indices and shadowed bindings. Aliased strings count once
**per binding** (conservative accounting). Reassignment replaces the old
reservation atomically; leaving a lexical block or procedure releases its
reservations even on cancellation, error or early return. The run returns
`BudgetExceeded` / `MM2-E-MEMORY-BUDGET` before any subsequent host effect if
a reservation would exceed either limit.

```csharp
var result = await new MacroRuntime().RunAsync(program, registry, host,
    maxLiveBindings: 200, maxLiveStringBytes: 262_144);
Console.WriteLine($"peak locals={result.Usage.PeakLiveBindings}, "
    + $"peak bytes={result.Usage.PeakLiveStringBytes}");
```

CLI options: `--max-live-bindings=N` and `--max-live-bytes=N`. Values must be
positive, cannot exceed defaults, and cannot be supplied twice. `--trace`
adds `peakBindings` and `peakStringBytes` to `TRACE_SUMMARY` without exposing
string contents. These peak counters are available on `MacroRunResult.Usage`
even when tracing is disabled; preflight-denied attempts report zero.

**Boundary:** these are conservative *retained lexical binding* limits, not a
hard OS/process memory quota. They do not measure temporary expression
allocations, runtime stacks, provider-owned buffers, or allocations inside
host callbacks. `maxStringBytes`, step/time budgets and external process
isolation remain separate protections. Source, smoke, CoreConsumer and CLI
checks have been authored; native build/positive/negative execution is
`NOT_EXECUTED` until a real SDK run verifies this exact SHA.

## Clock, deterministic tests and source encoding

The runtime uses one monotonic clock per execution for both `waituntil` and the
sliding 60-second `log` budget. Normal hosts use `Stopwatch`; a trusted mock host
can optionally implement `IMonotonicClock.MonotonicTime` to advance virtual time
inside `WaitAsync` and provider callbacks. Clock values must be nonnegative and
never regress (`MM2-E-CLOCK`). Predicate execution time counts against the
`waituntil` timeout. A predicate returning true only after the timeout has
expired yields false; `timeout=0ms` still evaluates once. The separate 10-minute
execution budget always uses real time and cooperative cancellation, not the
mock clock. These clocks do not provide a sandbox against hostile providers.

`MacroCompiler` rejects malformed UTF-16 input (`MM2-E-SOURCE-ENCODING`) before
lexing. The CLI decodes input files using strict UTF-8 and returns exit code 2
with `MM2-E-SOURCE-ENCODING` for invalid bytes. A leading UTF-8 BOM is allowed;
interior BOM characters remain invalid tokens.

## Built-in host I/O failure boundary

`wait`, `log` and the delay phase of `waituntil` use one Core-owned
`HostIoBoundary`. It checks the effective cancellation token before and after
calling the host, never retries a side effect, and maps a non-cancellation host
exception to a located, safe `MacroRunResult` fault:

- `MM2-E-HOST-WAIT` for `IExecutionHost.WaitAsync` failures (including
  `waituntil` polling delays).
- `MM2-E-HOST-LOG` for `IExecutionHost.LogAsync` failures.

The result contains the source span and any enclosing procedure call stack;
private exception text and log payloads are not copied into `ErrorMessage`.
When the effective cancellation token has been signalled, cancellation/time
budget takes precedence over a simultaneous host failure. An unrelated
`OperationCanceledException` thrown without token cancellation is a host
fault, **not** a user cancellation. Cleanup is attempted on these failures
through `IExecutionCleanup` as on other post-start exits. Host services must
still honor their token cooperatively; Core does not abandon an in-flight
callback or pretend that an uncooperative host has been stopped.

Plugin capability preflight failures also retain the failing command's
`ProviderId`, `CommandId` and source span with `MM2-E-PREFLIGHT`. Capability
IDs cannot contain whitespace/control characters, preventing multiline
permission diagnostics. `MacroValue.From(string)` rejects a null string at
its public API boundary.

Headless mock coverage is in `HostIoBoundaryTests.cs` and
`RuntimeSafetyTests.cs`. New tests are not counted as PASS until executed with
the actual .NET SDK.

## Exact numeric and value boundaries (RUN000020 source; native tests pending)

`MacroValue.AsInt32Exact()` is the public conversion for integer-required host
coordinates and `random(min,max)`. It accepts exactly representable integers
within the signed 32-bit range, including both endpoints, but **never truncates**
fractions or wraps out-of-range doubles. The Automation command pack uses it
for `click`, `move`, `scroll`, and `pixel` before invoking the host; invalid
coordinates produce a safe attributed `MM2-E-HOST` fault with no corresponding
host input. The Core built-in `random` reports `MM2-E-TYPE` for invalid bounds
and retains its half-open `[min,max)` contract for valid bounds. A host that
needs a wider integer type must expose its own validated plugin contract.

Public `MacroValue.From(string)` rejects malformed UTF-16 surrogate pairs rather
than silently replacing them during UTF-8 encoding. `MacroValue.From(TimeSpan)`
rejects negative durations, including sub-millisecond negative ticks. Provider
violations become controlled runtime host faults without exposing exception text.

Interruption is checked between capability preflight queries, after the main
script and after cleanup. A cancellation or real-time deadline arriving during
successful cleanup cannot yield a false `Completed` status. Cleanup still receives
`CancellationToken.None` so held input release is attempted. A cleanup failure
is reported as `MM2-E-CLEANUP` even if cancellation also occurred, because
unreleased physical input is a safety-critical fault. This is a cooperative
contract: Core cannot forcibly terminate an unresponsive host cleanup or plugin.

`ExactIntegerBoundaryTests` and `RuntimeInterruptionTests` are authored native
regressions. They are **NOT_EXECUTED** until built and run with the .NET SDK.

## Provider catalog and polling safeguards (RUN000021 source; native verification pending)

`CommandRegistry.MaxCatalogCommands` is **4096**. Provider registration stops
reading an oversized enumerable after its 4097th export; no partial provider
is installed. Registration and replacement check the projected catalog size
transactionally and preserve the previous compiled snapshot on failure.
`CommandDescriptor` caps metadata lengths: provider ID 256, version 64,
command ID 256, source name 128, capability 256, and help 8192 UTF-16 code
units. Metadata strings also require valid UTF-16 surrogate pairs, so
contract fingerprints cannot silently replace malformed Unicode. These bounds
are validated before invoking any host callback. A large
provider pack is indexed by stable ID/version once instead of scanning the
entire catalog per export.

`waituntil` counts each predicate evaluation against the normal step budget.
With a virtual `IMonotonicClock`, if **256 consecutive predicate checks** see
no clock progress while a positive timeout remains, the run fails with
`MM2-E-CLOCK-STALLED` rather than busy-spinning forever. Coarse monotonic
clocks may advance between polls; zero-timeout still checks once. User
cancellation and the real elapsed-time deadline retain precedence over the
clock-stall fault. This is a host contract violation (`Faulted`), not a normal
`Completed(false)` timeout.

Each `MacroRuntime.RunAsync` result now carries a non-empty, per-attempt
`MacroRunResult.RunId` (a `Guid`), including denied entry, cancelled, failed,
and completed attempts. Independent sessions have distinct IDs; the CLI
prints `RunId=...` alongside its status. The ID is for diagnostic correlation,
not a cryptographic token or stable replay identifier. Existing status and
error-code semantics are unchanged. All new assertions remain **NOT_EXECUTED**
until native .NET verification of this exact source SHA.

## Host-operation and cumulative requested-wait quotas (RUN000023 source; native pending)

`MacroRuntime.RunAsync` also accepts two optional stricter, per-session limits
at the **end** of its public parameter list, preserving older positional calls:

```csharp
var result = await new MacroRuntime().RunAsync(program, registry, host,
    maxHostOperations: 500, maxRequestedWait: TimeSpan.FromSeconds(30));
```

Defaults: **10,000 external host operations** and **10 minutes of cumulative
requested host wait duration** per run. The caller can only lower these values;
zero, negative and higher values throw `ArgumentOutOfRangeException` before
any host callback. One external operation means a `log`, `wait`, a delay inside
`waituntil`, or an invocation of a registered plugin action/function. It does
not count local arithmetic, local procedure calls, predicate evaluation, or
safety-critical `IExecutionCleanup.CleanupAsync`. A rejected operation is
never invoked. The wait quota counts **requested** durations (not real elapsed
time), including polling delays; a fake host that advances its virtual clock
instantly cannot bypass it. Host operation quotas are independent per session.

- `MM2-E-HOST-BUDGET`: external operation limit reached before the next call.
- `MM2-E-WAIT-BUDGET`: cumulative requested wait limit would be exceeded.

Both return `MacroRunStatus.BudgetExceeded` with the original source span,
call stack and `RunId`; plugin calls also retain provider/command identity.
Cancellation and the real deadline retain their existing priority. The
limits do not forcibly interrupt a noncooperative callback already in flight
and do not substitute for host-specific OCR, Screen Rule or OS permissions.

The headless CLI exposes `--max-host-ops=N` and `--max-wait-ms=N` (positive
integer milliseconds, maximum 600000) after the script path and optional
entry name, in any order with typed `--arg=` values. Malformed, repeated or
relaxed limit flags are rejected with `MM2-E-CLI-ARG` and exit code 2 before
source loading or host effects. Runtime budget exhaustion returns exit code 1.
Smoke, CoreConsumer and CLI positive/negative checks are authored, **not yet
executed** against a native .NET SDK for this source SHA.


## Operation accounting (RUN000047 source; native pending)

`Usage.HostOperations` counts quota-reserved actions, functions, waits and
logs. The four corresponding `*Attempts` properties sum to this total;
`CompletedHostOperations` counts accepted post-callback results. Cancellation,
provider faults and rejected result contracts can leave attempted operations
without completions. A denied operation does not increase either count.
Cleanup does not consume the quota. The `--trace` CLI summary exposes the
same bounded, argument-free counters without enabling additional effects.
