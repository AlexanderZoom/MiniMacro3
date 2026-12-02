# Next Stage Analysis — inter-macro coordination and universal provider extensions

**Status:** WAITING_FOR_OWNER_APPROVAL  
**Analysis base:** `8b9939c1dcd1e0d5ec234acc1bdf764683c2d005`  
**Implementation started:** NO  
**Product code changed by this analysis:** NO

This document is the approval gate required by the owner's specification
"Следующий этап развития MiniMacro2". No production implementation may begin
until the owner explicitly approves (or amends) this design.

## 1. Existing mechanisms found

The current repository already provides most infrastructure needed by the new
stage:

- `CommandDescriptor` callbacks are asynchronous and receive the effective
  runtime `CancellationToken`; therefore provider functions can perform real
  event-driven waits without polling.
- `CommandRegistry` already owns execution admission, cancellation, provider
  maintenance, quiescence and terminal shutdown. No new scheduler or MacroThread
  concept is needed in MiniMacro2.
- `SharedDataStore` is host-owned, scope-bound, immutable-value based and
  thread-safe. It already supplies get/set/remove/clear, atomic numeric add and
  structural compare-exchange.
- `MacroValue` already has all value kinds required for structured messages:
  number, string, bool, duration, array and dictionary. A new message or handle
  value kind is unnecessary.
- `MiniMacro2.Storage` is already an optional `netstandard2.0` provider.
  Core never opens the filesystem; the host owns path resolution and sandboxing.
- `LanguageEditorCatalog` already merges Core language items and registered
  provider metadata without invoking callbacks.
- Runtime value, host-operation, time and cancellation budgets already protect
  provider invocation and returned values.

The important gaps are narrower than the raw feature list: Shared Data has no
change revision/event source or atomic multi-key snapshot; no queue/signal
provider exists; Storage exposes only basic text file operations; Core has no
type-identification/bit functions; editor metadata does not have structured
Arguments/Returns/Errors fields.

## 2. Architecture decision

### Parser and grammar

**No parser or grammar change is proposed.**

Type identification and bitwise behavior will be normal functions. Message
queues, signals, Shared Data waits/snapshots and Storage extensions will be
provider commands/functions. This avoids new operators, precedence rules and
syntax compatibility risk.

### Core changes that are actually justified

Only three Core areas need changes:

1. add pure fallback built-ins for `type_of` and bit functions;
2. add a revision/event tracker and atomic snapshot/wait surface to the existing
   `SharedDataStore`, because all mutations must participate and an external
   wrapper cannot reliably observe direct public `TrySet/Remove/Clear` calls;
3. extend editor metadata additively so new functions expose structured
   arguments, return value and errors through the same catalog used by hosts;
4. add only the exact bundled recoverable Coordination data-error code to the
   existing fail-closed script catch policy. Budget/cancellation/safety faults
   remain noncatchable.

Everything else stays outside Core.

### New optional provider assembly

Inter-macro queues and signals should live in a new optional
`MiniMacro2.Coordination` `netstandard2.0` assembly. It owns no Windows,
FastFingers, UI, Screen Rule, image or MacroThread behavior.

A host creates one explicit `CoordinationStore(scopeId,...)` and registers it.
Macros communicate only when the host deliberately gives them the same store.
There is no process-global static bus.

## 3. Proposed user-facing API

### 3.1 Type identification

| Function | Contract |
| --- | --- |
| `type_of(value)` | Returns one of `"number"`, `"string"`, `"bool"`, `"duration"`, `"array"`, `"dictionary"`. One argument, any normal MiniMacro2 value. Pure. |

Example:

```minimacro
if type_of(value) == "dictionary" {
    log "structured"
}
```

It is a compatibility-preserving fallback built-in: an already-registered
external function with the same source name keeps precedence.

### 3.2 Bitwise functions

All bit functions use exact signed 32-bit integer operands represented by the
existing MiniMacro2 number type. Fractions, NaN/infinity (already impossible as
normal values), values outside Int32 and shift counts outside 0..31 fail with
the normal built-in type/data fault. Results remain exactly representable as
MiniMacro2 numbers.

| Function | Result |
| --- | --- |
| `bit_and(a, b)` | signed Int32 bitwise AND |
| `bit_or(a, b)` | signed Int32 bitwise OR |
| `bit_xor(a, b)` | signed Int32 bitwise XOR |
| `bit_not(value)` | signed Int32 bitwise complement |
| `bit_shift_left(value, count)` | 32-bit two's-complement left shift; high bits discarded |
| `bit_shift_right(value, count)` | signed arithmetic right shift |

Example:

```minimacro
local flags = bit_or(4, 8)
if bit_and(flags, 8) != 0 {
    log "flag 8 set"
}
```

No `& | ^ ~ << >>` tokens are introduced.

### 3.3 Structured message queues

Provider: `org.minimacro2.coordination`.

| Command/function | Syntax | Return |
| --- | --- | --- |
| send | `message_send queue, value` | unit |
| immediate receive | `message_receive(queue)` | result dictionary |
| awaited receive | `message_wait(queue, timeout)` | result dictionary |

Receive result is unambiguous without adding null:

- no message / timeout: `{"received": false}`
- received: `{"received": true, "value": <message>}`

Messages may contain any normal immutable MiniMacro2 value, including nested
arrays/dictionaries. `unit` is rejected.

Semantics:

- FIFO per queue;
- multiple producers and consumers are thread-safe;
- every successful receive removes exactly one message (at-most-once in-memory
  delivery);
- a waiter cancelled while still blocked is removed and cannot consume a later
  message;
- timeout does not consume a message;
- no active polling;
- cancellation is the runtime token, so user stop, runtime deadline and
  registry maintenance cancel the wait;
- a cancellation racing *after* a message has already been atomically claimed
  can still cause the runtime to report Cancelled and the in-memory message to
  be lost. Exactly-once processing is deliberately not promised; durable
  acknowledgement is a different feature.

Proposed bounded store defaults:

- 128 queue names;
- 256 retained messages per queue;
- 4,096 retained messages in the whole store;
- 4 MiB retained payload budget;
- 1 MiB maximum one message;
- queue name 256 UTF-16 / 1024 UTF-8 bytes;
- hard store ceilings remain bounded and constructor values may only be within
  documented maxima.

No `message_count` is proposed: it is inherently racy and encourages polling.

### 3.4 Signals

The same `CoordinationStore` exposes manual-reset named signals:

| Command/function | Syntax | Return |
| --- | --- | --- |
| set | `signal_set name` | unit |
| reset | `signal_reset name` | unit |
| query | `signal_is_set(name)` | bool |
| wait | `signal_wait(name, timeout)` | bool; true=set, false=timeout |

Initial state is false. `signal_set` is idempotent and wakes all current
waiters. A set signal lets future waiters complete immediately until reset.
Reset is idempotent. Wait is event-driven and cancellation-aware.

A bounded signal-name count is required (proposed default 1,024, hard maximum
4,096). False signals with no waiters do not need retained state, avoiding an
unbounded tombstone table.

### 3.5 Shared Data consistent snapshot and change wait

The current SharedData provider is retained. Two functions are added:

| Function | Syntax | Return |
| --- | --- | --- |
| snapshot | `shared_snapshot(keys)` | dictionary |
| wait change | `shared_wait_change(revision, timeout)` | bool |

`keys` is an array of unique string keys. The snapshot is taken under the
existing store lock and returns:

```minimacro
{
    "revision": "<opaque revision token>",
    "values": { "existingKey": value }
}
```

Missing requested keys are omitted from `values`. The revision token is an opaque string; scripts must not parse it. It is bound
internally to the exact SharedDataStore instance as well as its revision, so a
token from another store (even one using the same ScopeId) is rejected as a
Shared Data data error rather than accidentally matching.

`shared_wait_change(revision, timeout)` atomically checks the current store
revision. If it has already changed, it returns true immediately; otherwise it
awaits the next semantic store change. Timeout returns false. Cancellation
cancels the wait. There is no polling and no read-to-wait race.

The revision is **store-wide**, not key-specific. A change to another shared
key can wake the wait. The intended pattern is to take a fresh snapshot and
compare the keys of interest. This avoids per-key tombstones/change logs while
still providing lossless event notification.

A semantic change increments the revision. Replacing a value by a structurally
equal value, clearing an already-empty store, removing a missing key, or adding
zero without changing a counter does not create a false change.

Snapshot requests are bounded (proposed maximum 256 requested keys) and the
normal SharedData value/memory limits still apply.

### 3.6 Storage extensions

The existing `IFileStorageActions` is **not changed**, because adding members
would break every existing host implementation.

Add one optional public interface:

```csharp
public interface IAdvancedFileStorageActions : IFileStorageActions
{
    Task<bool> DirectoryExistsAsync(string path, CancellationToken token);
    Task<IReadOnlyList<string>> ListFilesAsync(string path, CancellationToken token);
    Task<IReadOnlyList<string>> ListDirectoriesAsync(string path, CancellationToken token);

    Task<string> CombinePathAsync(string left, string right, CancellationToken token);
    Task<string> GetNameAsync(string path, CancellationToken token);
    Task<string> GetDirectoryAsync(string path, CancellationToken token);
    Task<string> GetExtensionAsync(string path, CancellationToken token);

    Task CreateDirectoryAsync(string path, CancellationToken token);
    Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken token);
    Task CopyFileAsync(string source, string destination, bool overwrite, CancellationToken token);
    Task MoveFileAsync(string source, string destination, bool overwrite, CancellationToken token);
    Task DeleteFileAsync(string path, CancellationToken token);
}
```

The path operations are intentionally host-owned instead of imposing Windows or
Unix path syntax on MiniMacro2.

Proposed script surface:

| Function/action | Syntax |
| --- | --- |
| directory exists | `dir_exists(path)` |
| list files | `file_list(path)` |
| list directories | `dir_list(path)` |
| combine path | `path_combine(left, right)` |
| name | `path_name(path)` |
| directory component | `path_directory(path)` |
| extension | `path_extension(path)` |
| create directory | `dir_create path` |
| delete directory | `dir_delete path, recursive` |
| copy file | `file_copy source, destination, overwrite` |
| move file | `file_move source, destination, overwrite` |
| delete file | `file_delete path` |

Safety contract:

- every path continues to be resolved/authorized by the host inside its
  configured storage scope;
- both source and destination of copy/move must be independently scoped;
- no API accepts an unrestricted OS path by definition;
- enumeration is bounded to 4,096 returned entries and 1 MiB total UTF-8 path
  text, then sorted ordinally by the provider for deterministic output;
- each returned path must itself satisfy the provider path bound;
- destructive operations require `storage.files.write`;
- enumeration requires `storage.files.read`;
- path transformation functions require the advanced host interface but no
  filesystem capability because they do not access filesystem contents;
- `recursive` and `overwrite` are explicit booleans; there is no surprising
  destructive default.

Existing `file_exists/read/write/append` and old interface behavior remain
unchanged.

### 3.7 External provider resources

No new MiniMacro2 value type and no generic `resource_*` command pack is
proposed now.

The contract for a concrete provider is:

- a handle is an opaque string created by that provider;
- the macro must compare/pass/store it only as a string and must never depend on
  its internal format;
- the provider maintains the handle-to-resource table and validates scope,
  generation and stale handles;
- by default a handle is **provider-scope owned**, not runtime-session owned;
- it may pass between procedures and independent macros only when those macros
  use the same provider/store scope and the provider documents the resource as
  shareable;
- explicit release is provider-specific (for example
  `audio_close(handle)`), not a universal MiniMacro2 command;
- provider shutdown releases all remaining resources;
- the table must have a strict maximum count and, where applicable, TTL/idle
  expiry so a cancellation race after creation cannot produce an unbounded leak;
- stale/wrong-scope handles fail before acting on a resource;
- provider unload is allowed only after all registries/hosts using its callbacks
  are quiescent according to the existing maintenance/shutdown contract.

Automatic session-owned handles are **not** proposed because today's
`CommandDescriptor` callback has no generic registration hook for
"release this provider resource when this exact run ends". Adding such a Core
lifecycle API without a concrete provider would be premature framework design.
If a future real provider requires session-owned resources, that requirement
should justify a separate lifecycle API design.

## 4. Metadata contract

The existing metadata path is correct but not fully structured for the new
requirement. Today `CommandEditorMetadata` contains Syntax/InsertText/Example,
while purpose is `CommandDescriptor.Help`.

Proposed additive, backwards-compatible extension:

- preserve the existing 3-argument `CommandEditorMetadata` constructor;
- add an overload carrying `Arguments`, `Returns` and `Errors`;
- add immutable `Arguments`, `Returns`, `Errors` and `Capabilities`
  properties to `EditorCompletionItem`;
- `LanguageEditorCatalog.Create` projects capabilities directly from the
  descriptor and rich help fields from metadata;
- legacy descriptors continue to receive safe generic/fallback metadata.

All new built-ins and bundled provider commands in this stage must supply
nonempty purpose, syntax, argument description, return description, working
example and error description.

This gives FastFingers3 one canonical catalog to consume. MiniMacro2 will update
its FF3 integration guide, but will **not** modify FastFingers3 source in this
repository. Wiring these new fields into an actual FF3 AI-context UI remains an
FF3-side integration task.

## 5. What is deliberately not being implemented

- no import/include/module/procedure-library system in this stage;
- no new language operators for bitwise arithmetic;
- no extra string/array/dictionary functions without a demonstrated use case;
- no queue length/count polling API;
- no generic resource manager or new resource value kind;
- no Windows window/app/image/Screen Rule/MacroThread orchestration;
- no change to existing public Storage interfaces;
- no exact-once/durable message broker semantics.

## 6. Compatibility and versioning proposal

If the owner approves and implementation passes acceptance:

- package/file version: **1.2.0** (backward-compatible feature release);
- CLR `AssemblyVersion`: remain **1.0.0.0**;
- MiniMacro2 stored language/engine marker: remain **2**;
- Shared Data provider contract: change scope-bound prefix from `1-` to
  `2-` because its exported command contract changes;
- Storage provider version: **2** because new exports/contracts are added;
- Coordination provider starts at scope-bound `1-<scope hash>`.

No version is changed during the analysis/approval phase.

## 7. Error and cancellation policy

New provider data validation faults use stable provider-specific safe codes.
Resource/capacity limits use noncatchable budget codes. Normal timeout is a
normal function result, not an exception.

Suggested codes:

- `MM2-E-PROVIDER-COORD-DATA` — malformed queue/signal/message arguments;
  this exact bundled data code is added to the existing catchable-data whitelist;
- `MM2-E-PROVIDER-COORD-BUDGET` — queue/signal/message resource limit and remains noncatchable;
- existing `MM2-E-PROVIDER-SHARED-DATA/BUDGET` for Shared additions;
- existing `MM2-E-PROVIDER-STORAGE-DATA/BUDGET` for Storage validation.

Cancellation is never converted into timeout/false. If the runtime token is
cancelled, the overall macro remains Cancelled under existing runtime rules.

Provider-side timeouts are bounded to at most 10 minutes, matching the current
runtime maximum execution window. They are awaited asynchronously and do not
call `IExecutionHost.WaitAsync`.

## 8. C# contracts to reuse

Reuse unchanged:

- `CommandDescriptor`;
- `CommandRegistry`;
- `ProviderCommandException`;
- `MacroValue` and `MacroValueKind`;
- `IExecutionHost`;
- registry maintenance/shutdown/admission APIs;
- `LanguageEditorCatalog`;
- current Storage base interfaces.

New public contracts only where needed:

- `CoordinationStore`;
- `CoordinationProvider`;
- `IAdvancedFileStorageActions`;
- additive metadata properties/constructor overload.

No new Core scheduler, bus singleton, Windows service or MacroThread abstraction.

## 9. Automated acceptance plan

### Core language

- `type_of` for every normal kind and provider-shadow compatibility;
- bitwise positive/negative boundaries, Int32 endpoints, fractional/out-of-range
  rejection, shift 0/31 and invalid counts;
- metadata exactness and executable examples.

### Shared Data

- snapshot consistency under concurrent writer pressure;
- revision changes only for semantic mutations;
- snapshot+wait race where change occurs between both calls returns immediately;
- timeout without polling;
- blocked wait cancellation;
- clear/remove/add/CAS notification;
- independent stores isolated;
- existing SharedData tests unchanged and passing.

### Coordination

- FIFO with parallel producers/consumers;
- structured nested payloads and immutable aliases;
- same-store communication across independent runs and, where explicitly wired,
  separate registries;
- scope isolation;
- blocked wait cancellation does not steal a later message;
- timeout consumes nothing;
- signal broadcast/manual-reset semantics;
- queue/signal/message capacity and retained-memory rejection;
- no active polling (tests use controlled pending tasks/events);
- provider metadata examples compile and execute.

### Storage

- sandbox escape attempts for every source/destination operation;
- capability denial before effects;
- deterministic bounded listing;
- malicious/oversized host collections rejected;
- create/copy/move/delete behavior;
- explicit recursive/overwrite behavior;
- path helper results validated;
- old `IFileStorageActions` host still compiles/runs unchanged.

### Global regression

- full Linux solution build, warnings-as-errors, Roslyn/format/static/docs gates;
- Smoke and CoreConsumer;
- no handwritten production file above 800 lines;
- no new God Object;
- all prior 1435 scenarios remain passing plus new scenarios.

### .NET Framework 4.8

The direct `tests/MiniMacro2.Net48Consumer` acceptance must reference and
exercise Coordination, new Shared functions, language built-ins, advanced
Storage descriptors/host contract and the enriched metadata surface. Windows
build must remain 0 warnings / 0 errors and execute the net48 EXE successfully.

## 10. Implementation order after approval

1. metadata contract extension;
2. `type_of` + bitwise functions;
3. SharedData snapshot/revision/event wait;
4. new Coordination assembly/store/provider;
5. Storage advanced interface and commands;
6. resource-handle lifecycle documentation;
7. complete editor metadata/docs/examples;
8. Linux regression and fixes;
9. direct Windows net48 acceptance;
10. version 1.2.0 and final state/evidence closure.

This order establishes metadata first, then smallest Core language additions,
then stateful concurrency, then filesystem host surfaces.

## 11. Proposed DONE gates

A task is DONE only when its source behavior exists, relevant positive/negative
tests have actually executed successfully on an exact SHA, metadata/examples
match real executable syntax, docs are updated, and no required compatibility
gate regresses. Authored-but-unexecuted tests remain IN_PROGRESS.

The entire stage is COMPLETE only after all approved tasks are DONE and final
Linux + required Windows net48 evidence exists.

## 12. Approval decision required

The owner must explicitly accept or amend this design before any production
implementation begins. In particular, approval should cover:

- function-style bitwise API rather than new operators;
- new optional `MiniMacro2.Coordination` assembly;
- FIFO at-most-once in-memory messages;
- manual-reset signals;
- store-wide Shared Data revision wait plus atomic multi-key snapshot;
- host-defined advanced Storage path semantics;
- provider-scope opaque string resource handles with no generic resource type;
- additive structured editor metadata;
- planned final package version 1.2.0.

Until that decision, implementation is blocked by design.


## 13. Owner acceptance override — 2026-11-27

The owner explicitly changed the final acceptance criterion for this stage: a real
Linux-host run is **not required for release closure** because MiniMacro2 is consumed
by the Windows FastFingers application. The required release evidence is the exact
source Windows max-gate plus direct .NET Framework 4.8 acceptance. Linux remains
optional portability coverage and the earlier requirement for final Linux evidence
in sections 9–11 is superseded by this owner decision.

Exact product source `4a2ce4eaf5d2af1e0f4371872843cba0ebfedda7` passed
`MM2-NEXT-VERIFY-007`: build 0 warnings / 0 errors, Smoke 1471 passed / 0 failed,
CoreConsumer PASS, CLI PASS, native quality/format/analyzers PASS, canonical Bash
PASS, and `NET48_WINDOWS_ACCEPTANCE_PASS`.
