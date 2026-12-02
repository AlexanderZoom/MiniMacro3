# MiniMacro 2 — current C# host/provider API (provisional)

This describes the current public C# host/provider API. The source candidate
uses package/file version **1.2.0**. Exact source SHA
`4a2ce4eaf5d2af1e0f4371872843cba0ebfedda7` passed local Windows
max-gate acceptance `MM2-NEXT-VERIFY-007`: build 0 warnings / 0 errors,
Smoke 1471 passed / 0 failed, CoreConsumer and CLI PASS, native-quality
format/analyzers PASS, direct .NET Framework 4.8 acceptance PASS, and the
canonical Bash gate PASS. Git Bash on Windows is not treated as Linux-host
evidence; hosted Linux acceptance is recorded separately in Engineering
evidence. The normative language guide and plugin supplement remain
authoritative; this page does not promise built-in audio support or modify
FastFingers3.

## Package, assembly, language and provider versions

MiniMacro2 has four intentionally separate version domains:

- package/file version candidate: **1.2.0**, centralized in `Directory.Build.props`;
- CLR assembly binding version: **1.0.0.0**, kept stable for existing hosts,
  including .NET Framework 4.8;
- language/engine routing version: **2.0** / stored marker `2`;
- provider protocol versions: owned by each provider and changed only when that
  provider contract changes.

A package release must not silently change the stored macro engine marker or a
provider version. Smoke regression checks these boundaries together.

## .NET Framework 4.8 consumer boundary

The shipped libraries continue to target `netstandard2.0`; they do not target
Windows or FastFingers directly. A separate acceptance executable at
`tests/MiniMacro2.Net48Consumer` targets `net48` and references Core,
Automation, Storage, Coordination and Compatibility exactly as a .NET Framework 4.8 host can.

Exact source SHA `a3bcace07f512b37c98f3fc983022c577a91cdf4`
was built and executed on `windows-2022` in GitHub Actions run
`45958253013`: build 0 warnings / 0 errors, then
`NET48_CONSUMER_PASS` and `NET48_WINDOWS_ACCEPTANCE_PASS`. The consumer
executes current collection, compound-assignment, string/regex/math, JSON,
shared-data and editor-metadata surfaces through public APIs.

The acceptance executable is deliberately not added to `MiniMacro2.sln`:
the normal solution remains portable on Linux, while the net48 runtime test is
isolated to the technically necessary Windows job.

## Host-owned registration

A host constructs `CommandRegistry`, registers all permitted exports, compiles
source with `MacroCompiler`, then executes the resulting `CompiledProgram` with
`MacroRuntime`. `MiniMacro2.Core` does not load plugins or ask for permissions.
The optional `MiniMacro2.Automation` assembly can be excluded entirely.

```csharp
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

var registry = new CommandRegistry();
registry.Register(new CommandDescriptor(
    providerId: "example.audio", providerVersion: "1.0.0",
    commandId: "play", sourceName: "audio_play",
    kind: CommandKind.Action, minArgs: 1, maxArgs: 1,
    capability: "audio",
    invoke: (args, cancellation) => {
        cancellation.ThrowIfCancellationRequested();
        // Forward to the host's authorized audio service here.
        return Task.FromResult(MacroValue.Unit);
    },
    help: "Play a sample", argumentTypes: new[] { MacroValueKind.String }));

var compilation = new MacroCompiler().Compile("audio_play \"alert.wav\"\n", registry);
if (!compilation.Success) {
    // Present compilation.Diagnostics; DO NOT start execution.
}
// Supply an IExecutionHost with capability "audio" to run a valid program.
```

An executable standalone consumer source is in
`tests/MiniMacro2.CoreConsumer/Program.cs`. It registers an `audio_ready`
function as well and checks the mock trace. The example audio exports are
illustrative only; they are not bundled audio commands.

## Descriptors and metadata

`CommandDescriptor` provides `ProviderId`, `ProviderVersion`, `CommandId`,
`SourceName`, `Kind`, `MinArgs`, `MaxArgs`, `ArgumentTypes` (optional typed
signature), `ResultKind` (optional), `Capability`, `HasEffects`,
`RequiresCleanup`, `Help`, and the async `Invoke` delegate. The registry
returns a `CommandCatalog` through `Snapshot()`; its `Commands` list and
`Fingerprint` are readable by a headless consumer or future editor.
Descriptors are immutable. Caller-provided type lists are copied on creation.

### Atomic provider lifecycle (RUN000010)

For providers exporting multiple commands, prefer `RegisterProvider(exports)` instead
of registering each descriptor individually. It validates an entire single-provider,
single-version batch, including existing names and stable IDs, **before** publishing
any entry. A rejected batch leaves the old catalog and its compiled programs
unchanged. Empty, null, mixed-provider and mixed-version batches are rejected.

The host may call `ReplaceProvider(providerId, newExports)` after affected sessions
have finished. Replacement validates the new batch against all other providers
first, atomically removes the old provider exports and installs the new version,
then changes the registry generation. A failed replacement preserves the previous
provider callbacks and catalog generation. Missing providers cannot be replaced
implicitly. Registration, replacement and removal are refused while any session
holds a catalog lease; the host must cancel/join sessions before unloading.
This is a **host-coordinated lifecycle primitive**, not a plugin DLL loader or
in-process sandbox. Old compiled programs need explicit recompilation after any
successful catalog modification, even if stable source names remain the same.

Example:

```csharp
registry.RegisterProvider(new[] { actionDescriptor, predicateDescriptor });
// Later, after all affected sessions have completed:
registry.ReplaceProvider("example.audio", new[] { newerAction, newerPredicate });
```

### Strict UTF-8 source integration

For an independent host reading `.mm2` bytes, call
`MacroCompiler.CompileUtf8(byte[] bytes, registry, fileName)`. It rejects invalid
UTF-8 (including overlong sequences and surrogate byte sequences) with
`MM2-E-SOURCE-ENCODING`, accepts an optional leading UTF-8 BOM, and applies
the 4 MiB byte budget before decoding (`MM2-E-SOURCE-BUDGET`). No replacement
characters are inserted; if compilation fails, do not start execution. The
existing `Compile(string, registry)` also checks for malformed UTF-16 and has
its own source-size limit. The input `byte[]` is decoded only during compilation
and is not retained by the returned compiled program.

The registry **rejects** repeated registrations and name collisions. One
provider cannot mix versions inside one registry. A compiled program is tied
to the full catalog fingerprint **and** the originating registry instance and
registration generation. Removing and re-registering a provider with exactly
the same metadata does not permit execution of stale callback delegates: the
caller must recompile. Even an unrelated catalog edit currently requires
recompilation (conservative compatibility policy).

## Invocation and faults

The binder rejects unknown commands/functions, arity errors and statically
known literal, local-variable, expression and boolean/duration context type
mismatches. A known invalid operator operand is rejected even when the other
operand is dynamic; compatible unknown types remain runtime-checked. Assignments in branches and loops conservatively invalidate
previously inferred local types to avoid false compile-time rejection. Dynamic values are checked at
invocation, before the provider delegate is called. A host missing a required
capability fails preflight before any script action; it does not receive a
fabricated `false`/empty result. The host must enforce real OS permissions.
Core is **not** a sandbox for untrusted in-process plugins.

A capability change after preflight is rechecked immediately before invocation.
If the capability disappears, the provider is not invoked and the result is
`MM2-E-CAPABILITY` with stable provider/command identity. A capability getter
that fails at invocation produces `MM2-E-HOST-CAPABILITY` without leaking the
underlying exception message; cancellation has precedence.

Provider exceptions become `MM2-E-HOST` and expose `ProviderId`, `CommandId`,
source `Span` and `CallStack`, not the underlying exception text. Incorrect
result kinds become `MM2-E-RESULTTYPE`. Cancellation is `Cancelled`; the
provider callback receives the session token and must honor it.

For held keys and other leased resources, the host implements
`IExecutionCleanup.CleanupAsync`. Descriptors with `RequiresCleanup=true`
fail preflight when the execution host does not implement this interface.
Cleanup is invoked after completed, cancelled or faulted execution with an
uncancelled token. If cleanup itself fails, the result is `MM2-E-CLEANUP`.
Hosts should provide a separate cleanup/held-input state per concurrent
session. No GUI permission prompts are performed by Core.

## Automation command packs

`AutomationProvider.Register(registry, service)` always registers basic
`key`, `click`, `rule`, `ocr`. When `service` also implements optional
`IExtendedInputActions`, `IScreenQueryActions`, or `IRuleCommandActions`, it
registers respectively `keydown`/`keyup`/`type`/`move`/`scroll`,
`pixel`/`window_active`, and `sr_execute`/`sr_result`. Commands use the
same registry API as external providers; the parser has no hard-coded names.
Host adapters determine physical coordinates, key mappings, window matching,
OCR implementations, and rule semantics. Current mock fixtures do not
constitute real OS integration.

## Optional Windows physical cursor provenance (RUN000105 candidate)

A Windows application that cannot independently prove the coordinate unit of
third-party `x, y` integers can opt into the strict snapshot-bound host:

```csharp
using MiniMacro2.Automation;
using System.Threading;

// Only on a per-monitor-DPI-aware Windows thread; this does not install input hooks.
WindowsPhysicalDesktopSnapshot desktop = WindowsPhysicalDesktop.CaptureSnapshot();
var host = MacroExtEventHost.CreateStrictCursorHost(desktop);
// Connect the application's own permission-checked event callbacks here.
WindowsPhysicalCursorSample origin = WindowsPhysicalCursor.Capture(desktop);
await host.MoveAsync(origin, CancellationToken.None);
await host.MouseClickAsync(origin, CancellationToken.None);
await host.ScrollAsync(origin, 120, CancellationToken.None);
string color = await host.PixelAsync(origin, CancellationToken.None);
```

The OS-origin sample only proves the coordinates and captured monitor topology
*at sampling time*. It is not a promise that the cursor remains at the same
location later, or that the active window is authorized; the owning host remains
responsible for permissions, focus, and input effects. The library's own test
harness supplies **only in-memory** event callbacks and never moves the OS mouse.

With this constructor, untyped integer `MoveAsync`, `MouseClickAsync`,
`PixelAsync`, and `ScrollAsync` are refused, even when in bounds. This host does
not advertise script `mouse`/`screen` capabilities, because MiniMacro2 source
currently has no typed cursor sample token. The runtime thus fails capability
preflight before any script effects. Other capabilities are unchanged. To retain
existing numeric script commands, use `MacroExtEventHost(desktop.Layout)` **only**
if the application already validates external coordinate units as physical.
Snapshot identity and DPI/topology are checked before each typed operation and
again at the physical callback boundary. `HOST-03` acceptance still requires
real Windows evidence for the exact source SHA.

## Compatibility limits

There is no dynamic plugin loader, hot replacement of active providers, complete
flow-sensitive type inference across procedures, or actual FastFingers integration. All authored
C# tests must still be compiled and run before any related acceptance ID can
be marked DONE.

### Conservative procedure result typing (pending native validation)

When a named `proc`/`macro` has a single provable result kind across its
return-expression sites, the compiler propagates that kind into expressions,
conditions, built-ins and typed host command arguments. Local declarations
and assignments are tracked in order; branch and loop writes conservatively
invalidate types at control-flow joins. Non-recursive calls
through other known-return procedures are supported, including long forward
reference chains via dependency-indexed incremental inference. Mixed result kinds,
parameter-dependent results, `return` without a value, and recursive-only
cycles remain unknown and are validated at runtime. This does **not** guarantee
all paths return; a fallthrough still faults with `MM2-E-NOVALUE` when used
in an expression. Keyword spellings such as `If` or `RETURN` now produce
`MM2-E-KEYWORD-CASE` with a lowercase correction hint. Host command names
are not rewritten or case-folded.

This implementation and its new smoke tests are **not yet .NET-SDK validated**;
do not claim an acceptance criterion DONE until actual build and E2E evidence.

## Conditional type joins (RUN000015 source change)

The static binder tracks assignments across `if`/`else if`/`else` paths. If all
continuing paths assign the same statically known kind, subsequent conditions,
waits, and typed provider arguments are validated before any host effects.
Branches that return a value are excluded from the continuation join. A
missing `else` retains the original path; mixed kinds become unknown and are
checked at runtime. Lexical `local` shadowing never changes an outer variable.
Loop assignments are still invalidated conservatively. This is a static
analysis, not execution or evaluation of provider callbacks. New native smoke
scenarios must be executed before declaring these guarantees accepted.

## Immutable compile/runtime boundaries (RUN000016 source; native tests pending)

The public AST exposes read-only collections of statements, declarations, parameters
and expression arguments. Constructors copy caller-owned lists, so changing an input
list after constructing a node cannot retarget a compiled program. Lexer token lists,
parse/compiler diagnostics, catalog metadata and runtime call stacks likewise reject
list mutation. A host command receives a read-only snapshot of the exact argument
values validated by the runtime; it cannot rewrite them while its asynchronous
callback is pending. These guarantees protect API-level collection ownership, **not**
process isolation from untrusted plugin DLLs. Hosts still own plugin trust and permissions.

`ScriptParser` rejects malformed caller-supplied token sequences that omit the final
EOF or contain multiple EOF markers. Identifiers remain ASCII-only, including digits
after their first character. Unicode text remains fully supported in string literals
and comments. A non-ASCII digit in an identifier is a lexical error, not a valid name.

The new negative CLI fixture `tests/Fixtures/unicode_identifier_invalid.mm2` and
`ImmutableBoundaryTests` are authored regressions; do not count them as passed until
an actual .NET SDK executes the tests for the exact source SHA.

### Large source analysis safety (RUN000019; native validation pending)

Semantic diagnostics are capped at 256 plus one explicit truncation marker.
Return-type inference revisits only dependent procedures when a previously
unknown result becomes provable. Host capability preflight walks long
transitive procedure chains without recursively invoking the CLR call stack.
The interpreter still enforces its independent 64-frame execution limit.
Authored tests require native .NET execution before acceptance.

## Host numeric/value contracts and interruption (RUN000020; native verification pending)

The public `MacroValue.AsInt32Exact()` converts a `number` to a signed `int`
only if the value is integral and in range. Host adapters should call it **before**
mouse/input operations rather than using a C# cast that silently truncates
fractional coordinates. The independent Automation pack now does so for
`click`, `move`, `scroll` and `pixel`. Core uses the same check for
`random(min,max)`, preserving its upper-exclusive integer interval.

`MacroValue.From(string)` validates surrogate pairs with strict UTF-8 encoding;
`MacroValue.From(TimeSpan)` rejects negative durations. These are value-boundary
invariants, not a replacement for host capability and resource policies.

`MacroRuntime` checks cancellation between preflight capability requests and
again after cleanup. Cleanup is always attempted after execution, even on
cancel/time-budget failure. A failed cleanup reports `MM2-E-CLEANUP` as a
safety-critical fault, while successful cleanup does not hide cancellation
or expiration that happened during release. Host callbacks remain cooperative;
Core cannot forcibly terminate a non-cooperative provider.

Authored mock-host, independent CoreConsumer, and CLI negative tests are pending
actual .NET SDK execution. Do not mark acceptance DONE from static checks alone.

## Large plugin catalogs and per-run correlation (RUN000021 source; native pending)

A host can register at most `CommandRegistry.MaxCatalogCommands` (4096) total
exports, including all providers. `RegisterProvider` and `ReplaceProvider`
remain atomic on collisions, inconsistent versions, duplicate stable IDs,
or catalog overflow; a rejected batch cannot change an existing compiled
program's binding. Provider metadata is size-bounded to avoid allocating
unbounded catalog identities from untrusted plugin descriptions. The
`CommandCatalog.Fingerprint` uses culture-invariant numeric formatting so
host locale changes do not alter the contract hash. These restrictions apply
to public C# callers; Core does not load or sandbox plugin assemblies.

`MacroRunResult.RunId` is a new immutable `Guid` for correlating one invocation
across success, preflight denial, cancellation and runtime faults. It is
assigned by `MacroRuntime.RunAsync`, not by a plugin. It does not contain
source text, input values, or credentials. Two concurrent executions of the
same `CompiledProgram` receive different IDs. No existing constructor
parameters or status codes are removed. See the independent CoreConsumer and
`RegistryScaleAndRunDiagnosticsTests` for authored integration checks.

## Parameterized entry macros (RUN000022 implementation, native verification pending)

`MacroRuntime.RunAsync` accepts an optional `entryArguments` list of `MacroValue` alongside
`entryName`. It is a host-facing API; the implicit top-level script never takes arguments.
For example:

```csharp
var program = new MacroCompiler().Compile(
    "macro Start(name, attempts = 2) {\nlog name\nreturn attempts\n}\n", registry);
if (!program.Success) throw new InvalidOperationException("Invalid script");
var result = await new MacroRuntime().RunAsync(program.Program!, registry, host,
    entryName: "Start", entryArguments: new[] { MacroValue.From("Alice") });
```

Required arguments must be supplied positionally; trailing literal defaults are
applied in declaration order. The caller's list is copied before asynchronous
execution, so later list edits cannot alter the session. `Unit`/null arguments,
missing or excess arguments, and an entry name that is not a `macro` are rejected
before host actions. Input string limits apply before the entry body executes.
Existing callers without `entryArguments` retain their prior behavior, except
that an explicitly selected entry with only optional parameters now runs with
defaults rather than being rejected.

The headless CLI accepts `minimacro2 file.mm2 EntryName --arg=string:Alice
--arg=number:3`. Other supported literal prefixes are `bool:true`, `bool:false`,
and `duration:250ms` / `duration:1s` / `duration:2min`. Shell quoting is
required for values containing spaces. Invalid typed CLI literals produce
`MM2-E-CLI-ARG` and exit code 2; invalid entry arity produces
`MM2-E-ENTRY-ARGS` and exit code 1. Do not pass secrets in command-line
arguments (shell history and process listings may expose them).

Host plugin actions are required to return `MacroValue.Unit`, even when the
descriptor does not specify `resultKind`. Returning a non-unit value is a
located `MM2-E-RESULTTYPE` runtime fault. Functions must return a non-unit
value and satisfy their declared `resultKind` when provided.


## Configuring external effects (RUN000023; native verification pending)

The Core-only public API exposes `maxHostOperations` (1..10000) and
`maxRequestedWait` (positive, at most 10 minutes) as optional trailing
`MacroRuntime.RunAsync` arguments. These are stricter runtime quotas, not
provider metadata and not a permission grant. All external command callbacks,
`log` and `wait`/`waituntil` delays consume the same operation allowance;
requested waits additionally consume the cumulative wait allowance.
Rejections occur before invoking the affected host operation. `IExecutionCleanup`
is not quota-counted because physical input must still be released on failure.

```csharp
var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
    maxHostOperations: 20, maxRequestedWait: TimeSpan.FromSeconds(15));
if (result.ErrorCode == "MM2-E-HOST-BUDGET" || result.ErrorCode == "MM2-E-WAIT-BUDGET")
    Console.Error.WriteLine($"Run {result.RunId} exceeded a host quota");
```

The CLI accepts `--max-host-ops=20 --max-wait-ms=15000`; it never allows
raising either ceiling. Mock E2E, independent CoreConsumer and CLI tests have
been authored, but are **NOT_EXECUTED** until native SDK validation.

## Runtime-host-bound command callbacks (RUN000025 source; native validation pending)

**Security boundary:** registration-time service objects must not become the
execution target of a different runtime session. The original two-argument
`CommandDescriptor` callback remains supported for explicitly host-independent
providers, but it can close over external state and therefore remains a host
trust decision. New providers should use the three-argument overload:

```csharp
registry.Register(new CommandDescriptor(
    "example.audit", "1", "record", "audit", CommandKind.Action,
    1, 1, "audit", async (runtimeHost, args, token) => {
        await runtimeHost.LogAsync("Audit requested", token).ConfigureAwait(false);
        return MacroValue.Unit;
    }, argumentTypes: new[] { MacroValueKind.String },
    requiredHostInterface: typeof(IExecutionHost)));
```

The callback receives the **actual `IExecutionHost` passed to `RunAsync`**.
`RequiredHostInterface` is optional for host-bound providers; when specified,
Core verifies it before any script-side effects (including an earlier `log`)
and rechecks immediately before invoking the command. A missing interface
returns `CapabilityMissing / MM2-E-HOST-CONTRACT`, with source span and stable
provider/command IDs. Capabilities remain independently required and checked;
implementing an interface never grants a capability. Host-contract identity is
part of the catalog fingerprint, so changing it requires recompilation.

`AutomationProvider.Register(registry, service)` still uses `service` to select
which **command groups** are exported, but the registered callbacks do not
capture that object. Each runtime host must implement `IAutomationActions` and,
for the selected groups, the appropriate optional interfaces. Thus one compiled
program can run against separate hosts without routing input or screen queries
to the registration service. A host that lacks an optional interface cannot
silently redirect to another service, even if it advertises the capability.

Host-independent legacy plugin delegates remain source-compatible. Their
captured state and trust remain the owning application's responsibility; Core
is not a security sandbox for arbitrary in-process delegates. The legacy
`CommandDescriptor.Invoke` property is not an alternate invocation route for
host-bound descriptors; such descriptors must execute through `MacroRuntime`.
The runtime still requires cooperative cancellation and per-session cleanup.
The new mock E2E and CoreConsumer checks are **authored, NOT_EXECUTED** until a
real .NET SDK builds and executes the exact source SHA.

## MacroExt event compatibility bridge (RUN000026, pending native tests)

`AutomationProvider.RegisterAll(registry)` publishes all 13 Automation
commands without any registration-time service; the actual runtime host must
provide the relevant capabilities and interfaces. The original
`Register(registry, service)` still selects groups based on the service.

`MiniMacro2.Automation.MacroExtEventHost` is an optional event-shaped host
implementation for synthetic and application-provided callbacks. It binds
actual execution-host events rather than a registration-time service. The
adapter maps keyboard/mouse/type/pixel/screen-rule events and adds explicit
OCR/window/rule-state hooks, with cancellation and held-key cleanup. The
legacy `System.Drawing.Color` event is represented as a strict `#RRGGBB`
string to preserve the independent cross-platform library boundary. See
`docs/16_MACROEXT_EVENT_ADAPTER.md` for a runnable C# sample and limitations.
This code has **not** yet passed native build or E2E tests.

### Optional exclusive host session lease (RUN000027, native verification pending)

Hosts that own physical input or non-shareable devices can implement
`MiniMacro2.Core.Hosting.IExecutionSessionLease` in addition to `IExecutionHost`:

```csharp
public IDisposable? TryAcquireSession(); // null = currently occupied
```

The runtime acquires the lease after validating the entry arguments, but before
capability inspection, callbacks, or logging. The lease remains held through
`IExecutionCleanup.CleanupAsync` and is disposed on success, cancellation,
preflight denial and faults. A busy host returns `MM2-E-HOST-BUSY` without any
side effect; an acquisition or disposal exception is redacted as
`MM2-E-HOST-LEASE`. The host owns the actual exclusivity primitive; Core does
not serialize unrelated host instances or impose the interface on legacy hosts.

`MacroExtEventHost` supplies this contract and also quarantines uncertain
held-key state after a failed cleanup. See `16_MACROEXT_EVENT_ADAPTER.md`.
These APIs and tests have **NOT** yet passed native .NET compilation.

## Live local-value memory accounting (RUN000028 source; native pending)

The Core-only `MacroRuntime.RunAsync` API exposes optional
`maxLiveBindings` (1..4096) and `maxLiveStringBytes` (1..8,388,608).
Both are stricter-only per-run limits and are independent of the older
per-value `maxStringBytes` (1..1,048,576).

```csharp
var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
    maxLiveBindings: 256, maxLiveStringBytes: 512_000);
if (result.ErrorCode == "MM2-E-MEMORY-BUDGET")
    Console.Error.WriteLine("Too many simultaneously retained local values");
Console.WriteLine(result.Usage.PeakLiveStringBytes);
```

The interpreter charges local declarations, parameters, `for` indices and
shadowed variables; assignments adjust reservations atomically. Lexical
scopes release their reservations through `IDisposable` even on errors and
returns. The counters represent conservative UTF-8 bytes retained by lexical
bindings (aliases charged per binding), not host allocations or OS memory.
No Automation dependency is introduced.

## Atomic host plugin catalog reconciliation (native verification pending)

Use `CommandRegistry.ReplaceCatalog(IEnumerable<IEnumerable<CommandDescriptor>>)`
when a host wants to publish a **complete** replacement set of provider exports.
Unlike `ReplaceProviders`, the set is authoritative: absent providers are removed;
new providers are installed; present providers may be upgraded in one generation.
An empty outer collection intentionally clears the registry. Every inner batch
must be nonempty, contain exactly one provider/version, and satisfy the same
command name, stable ID and catalog size constraints as `RegisterProviders`.

Use `RemoveProviders(IEnumerable<string>)` to atomically unload a nonempty set
of existing providers; duplicates or unknown IDs abort without changes. Both
operations reject mutation while a compiled execution lease is active. A
successful operation invalidates all previously compiled catalog snapshots,
including unchanged commands, to prevent stale callback invocation.

The host remains responsible for loading code and checking trust, capabilities,
permissions and plugin lifetimes. Core never loads plugin DLLs. See
`ProviderCatalogReconciliationTests` and the independent CoreConsumer for
positive/negative/reload/rollback/E2E scenarios; execution evidence is pending.

For full reloads that must preserve built-in Automation commands, include
`AutomationProvider.CreateDescriptors()` in the replacement batches. The
`CreateDescriptors(IAutomationActions)` overload includes only command groups
advertised by the service's interfaces. Both return immutable descriptor
snapshots; runtime host binding and capability checks remain mandatory. Existing
`RegisterAll`/`Register` delegate to these factories without changing their
public signatures or host lifetime rules.

## Optimistic host catalog reconciliation (source implemented; native verification pending)

Hosts coordinating multiple plugin managers can use `CommandCatalog.Revision` as an
opaque, registry-specific compare-and-swap token. Unlike `Fingerprint`, it changes
on **every successful callback replacement**, including a reload with unchanged
metadata. A revision from a different registry cannot authorize a mutation.

```csharp
var revision = registry.Snapshot().Revision;
var transaction = new ProviderCatalogChanges(
    additions: new[] { pluginBExports },
    replacements: new[] { pluginAUpdatedExports },
    removals: new[] { "plugin.retired" });
if (!registry.TryApplyChanges(revision, transaction))
{
    // Another host manager changed the catalog: re-read, re-plan, recompile.
}
```

`ProviderCatalogChanges` snapshots all input enumerables before any registry
mutation; every provider ID may appear in **only one** of add/replace/remove.
Add requires absence; replace/remove require presence. Invalid inputs, collisions,
missing providers, or a catalog above 4096 commands throw without partial effects.
A stale/foreign revision returns `false` without changing the catalog. A genuinely
empty transaction succeeds without incrementing the revision. An active macro
session rejects mutations even with a current revision; cancel and await the
session before unloading a plugin DLL. A successful nonempty transaction invalidates
compiled programs from earlier generations. `TryReplaceCatalog(revision, exports)`
provides guarded whole-catalog reload, including empty unload. This is host
coordination, **not** a permission sandbox or dynamic plugin loader.

A `CommandCatalog.Revision` is process-local: do not serialize it for durable
checkpoints or compare it across processes. For persistent descriptive metadata
use `Fingerprint` instead, but never use that fingerprint as an optimistic
concurrency guard for callback lifetime.

Bulk registration and reload use one transaction-local `ProviderCatalogBuilder` to
index stable command IDs and provider versions across all staged exports. This
avoids repeated whole-catalog scans for each single-command provider. Indexes
are never shared across sessions or exposed as mutable global state. A failed
bulk transaction discards its candidate and indexes together.

## Static flow facts and capability preflight (RUN000037 source)

Literal `true`/`false` (including `not`), `while false`, `repeat 0`, and
descending literal `for` ranges are now recognized without executing host or
user code. These facts improve control-flow type joins, return-path analysis,
and entry-specific host capability admission. Unreachable source still undergoes
syntax and binding validation; unknown/dynamic conditions are conservative.
See [the precise preflight rules](20_STATIC_FLOW_PREFLIGHT.md) and executable
`HostReachabilityTests`, `StaticFlowTypingTests`, and CoreConsumer coverage.
The tests are authored, not native-PASS until a real .NET run on this SHA.

## Provider input admission and unload safety

The public registry checks terminal shutdown, maintenance and active-session gates
before enumerating application-owned provider exports, then rechecks before commit.
Stale `TryReplaceCatalog` revisions and `ReplaceProviderIfVersion` version guards
are refused without invoking retired plugin iterators. See
[provider admission boundary](34_PROVIDER_INPUT_ADMISSION.md) for the host's
plugin-lifetime responsibility and the non-interruptible synchronous iterator limitation.

### Optional OS-origin cursor script commands (RUN000107)

For real Windows mixed-DPI environments, do not guess whether a third-party
`x,y` comes from physical or DPI-logical units. Use a strict OS-sourced cursor
host plus the **separate** `PhysicalCursorCommands.Register(registry)` export
pack from `MiniMacro2.Automation`. The four language commands are
`cursormove`, `cursorclick`, `cursorscroll 120`, and `cursorpixel()` (function).
They take no raw screen coordinates, reading the native cursor afresh on each
invocation. `cursorclick` declares resource cleanup; host callbacks are still
authorization- and environment-owned, not emitted by the standalone library.
The ordinary AutomationProvider remains opt-in and is **not** automatically
registered by this cursor command pack. Strict mode continues to deny
`click x,y` even if AutomationProvider was explicitly registered too.
The corresponding Smoke tests are deterministic; real owner-hardware results
must be recorded separately for the exact GitHub SHA.


## Next-stage coordination and storage API

The approved next-stage implementation keeps parser/lexer/AST unchanged.

Core adds pure fallback builtins `type_of` and the six `bit_*` functions,
plus additive editor metadata fields. Existing `SharedDataStore` is the only
stateful Core-owned component that needed extension: `Snapshot(keys)` and
`WaitForChangeAsync(revision, timeout, token)` provide an atomic multi-key
view and event-driven revision wait without an external wrapper missing direct
public store mutations.

`MiniMacro2.Coordination` is a separate optional `netstandard2.0` assembly.
The host owns a bounded `CoordinationStore`; sharing that exact store is the
explicit scope boundary for FIFO messages and manual-reset signals. There is no
static/global bus.

`MiniMacro2.Storage` keeps `IFileStorageActions` intact and adds
`IAdvancedFileStorageActions`. Path syntax/root confinement remain host-owned.
See `57_STORAGE_PROVIDER.md` and `61_COORDINATION_PROVIDER.md`.

External resources remain provider-owned and may use opaque string handles
under the lifecycle rules in `62_OPAQUE_PROVIDER_RESOURCE_HANDLES.md`; no
new `MacroValueKind` or generic resource manager was introduced.

Provider protocol versions for this feature surface are Shared Data `2-<scope
hash>`, Storage `2`, Coordination `1-<scope hash>`. The language/engine
marker remains `2`. Package/file version is bumped only at the verified
feature-release closure.
