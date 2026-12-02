# MiniMacro 2 — language diagnostics and recovery

This reference describes **compiler** diagnostics. A failed compilation has no
executable `CompiledProgram`; the host must not run any earlier script actions.
The public `Diagnostic` exposes `Code`, `Message` and `Span` (`File`, 1-based
`Line`/`Column`, zero-based UTF-16 `Offset`, UTF-16 `Length`). Do not treat a
message as a stable machine-readable contract; use `Code` and span instead.

Parsed expression AST nodes additionally expose `Extent`, covering the entire expression
(including grouping parentheses), while `Span` retains the precise operator/name
diagnostic anchor. Both use UTF-16 offsets; line and column are 1-based.

| Code | Trigger | Recommended correction |
| --- | --- | --- |
| `MM2-E-SOURCE-ENCODING` | Invalid UTF-8 bytes or unpaired UTF-16 surrogate in string source; precise first invalid source location | Save as valid UTF-8, optionally with a leading BOM; for string APIs supply paired Unicode surrogates. |
| `MM2-E-SOURCE-BUDGET` | Source exceeds 4 MiB in UTF-8 | Split or shorten the script. |
| `MM2-E-LEX` | Illegal token or character | Check ASCII identifier spelling (`[A-Za-z_][A-Za-z0-9_]*`) and remove unsupported punctuation, including Unicode digits in names. |
| `MM2-E-KEYWORD-CASE` | Language keyword written with uppercase/mixed-case letters | Write language keywords in lowercase (for example, `if`, not `If`). Host command names remain case-sensitive. |
| `MM2-E-LEX-PAREN` | Unmatched parenthesis | Balance parentheses. |
| `MM2-E-LEX-BRACKET` | Unmatched array bracket | Balance `[` and `]`; line breaks are allowed inside an open array literal. |
| `MM2-E-STRING` | Unterminated string, escape, or invalid surrogate | Close the quote and use valid escapes or paired Unicode surrogates. |
| `MM2-E-NUMBER` | Non-finite/overflowed numeric literal | Use a finite decimal literal. |
| `MM2-E-DURATION` | Unknown duration suffix or overflow | Use `ms`, `s`, or `min`, within the representable range. |
| `MM2-E-PARSE` | Missing statement part or unexpected token; common grammar mistakes report a specific message and anchor the responsible token | Follow the concrete correction in the message; collection/argument/parameter separators, missing expressions and block delimiters are diagnosed at the offending token. |
| `MM2-E-CALL-KIND` | A known function was invoked as an action, an action was used as a value expression, or `run` targeted a function/external command | Functions must be used in expressions or assigned; actions are standalone statements; use `run Name(...)` only for declared macros/procedures. |
| `MM2-E-COMPARE-CHAIN` | Repeated relational or equality operator without an explicit conjunction | Write `a < b and b < c` instead of `a < b < c`. |
| `MM2-E-BINARY-TYPE` | Incompatible operands, including a known invalid operand paired with an unknown one | Use explicit `text(...)` conversion, matching duration types, or numeric operands. |
| `MM2-E-BOOL-TYPE` | Known non-boolean operand of `and`/`or`, even if its peer is dynamic | Supply a boolean expression. |
| `MM2-E-BUILTIN-TYPE` | Statically known wrong built-in argument type | For example, `number("42")` rather than `number(42)`. |
| `MM2-E-INDEX-TYPE` | Indexed target/type mismatch: arrays require exact integer indices and dictionaries require string keys | Use `items[0]` for arrays or `map["key"]` for dictionaries. |
| `MM2-E-READONLY` | Assignment or indexed replacement targets a `const` binding | Assign to a mutable `local` alias instead; immutable array/dictionary values ensure the original const is unchanged. |
| `MM2-E-REGEX` | Regular-expression pattern is syntactically invalid | Correct the .NET-compatible pattern; this is a catchable data error. |
| `MM2-E-REGEX-BUDGET` | Regex pattern exceeds 4096 characters or regex replacement exceeds 4096 matches | Shorten/simplify the pattern or reduce the input; runtime reports this as `BudgetExceeded` and script catch cannot suppress it. |
| `MM2-E-REGEX-TIMEOUT` | Regex evaluation exceeds the bounded operation timeout | Simplify the pattern to avoid catastrophic backtracking; runtime reports `BudgetExceeded` and script catch cannot suppress it. |
| `MM2-E-TIME-FORMAT` | `datetime(format)` received an invalid invariant .NET DateTimeOffset format | Correct the format string; this is a catchable data error. |
| `MM2-E-PROVIDER-SHARED-KEY` | `shared_get` requested a missing key | Check `shared_has` first or handle this catchable provider data error. |
| `MM2-E-PROVIDER-SHARED-DATA` | Shared-data provider received a dynamically invalid key/value | Supply a nonempty string key and a normal non-unit value. |
| `MM2-E-PROVIDER-SHARED-BUDGET` | Shared key/value/store entry or retained-memory limit would be exceeded | Reduce shared state; runtime reports `BudgetExceeded` and script catch cannot suppress it. |
| `MM2-E-PROVIDER-STORAGE-DATA` | Storage provider received a dynamically invalid path/name/text/value | Correct the value; this bounded provider data error is catchable. |
| `MM2-E-PROVIDER-STORAGE-JSON` | JSON is malformed, contains duplicate keys/null, or contains a MiniMacro2 kind that JSON cannot represent | Correct the JSON/value; this data error is catchable. |
| `MM2-E-PROVIDER-STORAGE-BUDGET` | Storage text/JSON/persistent value exceeds provider size, depth, or element limits | Reduce the data; runtime reports `BudgetExceeded` and script catch cannot suppress it. |
| `MM2-E-PROVIDER-COORD-DATA` | Coordination provider received an invalid queue/signal name, timeout, message value, or other data argument | Correct the value; this exact bundled data error is catchable. Cancellation remains a distinct run status. |
| `MM2-E-PROVIDER-COORD-BUDGET` | Coordination queue/signal/waiter/message count or retained-memory limit would be exceeded | Reduce pending coordination state; runtime reports `BudgetExceeded` and script catch cannot suppress it. |
| `MM2-E-DICT-DUPLICATE` | A dictionary literal repeats the same ordinal/case-sensitive string key | Keep each literal key unique; use `dict_set` or indexed assignment for intentional replacement. |
| `MM2-E-NOVALUE` | A procedure definitely returns `unit`, or a conditional path returns no value at runtime | Use `run Proc()` for a side-effect-only procedure, or return a value on every executed path. |
| `MM2-E-PARAM-DEFAULT` | Nonconstant default expression | Use a literal or a negative numeric literal. |
| `MM2-E-PARAM-ORDER` | Required parameter after optional | Move all required parameters before optional ones. |

For source-encoding error coordinates, including BOM, CRLF, supplementary
characters and the source-size precheck, see
[the strict source encoding contract](25_STRICT_SOURCE_ENCODING_PARITY.md).

## Diagnostic precision policy

For grammar errors that can be identified unambiguously, `MM2-E-PARSE` keeps
its stable code but reports the concrete cause and points `Span` at the token
the user should edit. Current covered cases include trailing or doubled commas,
missing collection/argument/parameter separators, missing values after
operators or dictionary colons, empty index/group expressions, missing
conditions/range endpoints, unexpected top-level braces, and missing block
delimiters. For example, `["value",]` anchors the diagnostic on the comma, not
on the following `]`.

Known invocation names are also distinguished from unknown names.
`MM2-E-CALL-KIND` means the name exists but was used with the wrong invocation
form. `MM2-E-UNKNOWN-COMMAND` and `MM2-E-UNKNOWN-FUNCTION` remain reserved
for names that genuinely cannot be resolved in that role.

## Recovery and safety

The lexer consumes an invalid escaped string through its closing quote (or line end)
so its contents do not become spurious identifiers. Repeated calls to `Lexer.Tokenize()`
return the same token sequence.

The parser attempts to report multiple independent syntax errors in a single
source. A malformed statement inside `{ ... }` must not consume the closing
brace belonging to its block; an unmatched brace at document level must be
consumed so parsing can continue. Recovery is for diagnostics only: **any**
compiler diagnostic prevents execution. Type checks reject provably invalid
operators and built-in calls before host effects. A known invalid operand of
`and`, `or`, arithmetic, or ordered comparison is rejected even when the
other operand is unknown. Unknown-compatible expressions remain runtime-checked. A local procedure with no value-returning path is rejected at compile time if
used as an expression; `run` remains valid. A procedure that returns a value
only on some paths is conservatively accepted by the compiler, but a path
returning `unit` fails at runtime with `MM2-E-NOVALUE`.
A procedure with uniformly known return-expression types can propagate that type to
call sites, including through a non-recursive call chain. Local declarations and
straight-line assignments are tracked in source order. Branches are examined
independently. At a post-branch join, only types that agree on every
continuing path are preserved; a branch that returns is excluded from the
join. Lexical shadowing does not change outer variables. Loop assignments
remain conservatively unknown; parameters and unprovable types remain dynamic. This catches provable
mismatches such as `if NumberProc()`, `wait BoolProc()` and typed host-command
arguments before any host effects. Inference is intentionally conservative:
parameter-dependent, mixed-kind, unit-returning, and recursive result cycles
stay unknown. It does not prove that a procedure returns on every path;
conditional fallthrough still produces `MM2-E-NOVALUE` at runtime.
Values of unknown static type
(e.g. procedure parameters) are checked again at runtime; this is not a
security boundary or a guarantee that a dynamically typed expression succeeds.

## Examples

```minimacro
# Valid, both comparisons produce bool:
if 1 < 2 and 2 < 3 {
    log "ordered"
}

proc Offset(amount = -2) {
    return amount
}
log text(Offset())
```

```minimacro
# Rejected at compilation: neither log can execute.
log "before"
local result = "number " + 2
log "after"
```

Diagnostics are reported with the original source filename when passed to
`MacroCompiler.Compile(...)` or `CompileUtf8(...)`. CLI returns a nonzero exit
code on compilation failure. For host command, capability and execution faults,
see `IMPLEMENTATION_GUIDE.md` and `RESOURCE_LIMITS.md`.

## Host runtime faults (not compiler diagnostics)

`MM2-E-HOST-WAIT` and `MM2-E-HOST-LOG` identify failures of the host's
built-in wait and log services, respectively. Both preserve the script source
span and procedure stack, redact host exception messages and prevent later
script effects. `waituntil` delay failures are reported as `MM2-E-HOST-WAIT`,
not as a generic expression type error. `MM2-E-PREFLIGHT` identifies a
capability-query failure before execution and now includes the affected
provider/command identity and source span. Cancellation and time budget
expiration remain distinct statuses even if a host simultaneously throws.


## Compiler resource-exhaustion diagnostics (RUN000018, native verification pending)

The UTF-8 source-size gate (4 MiB) remains unchanged. Lexing stops after
200,000 emitted tokens (`MM2-E-TOKEN-BUDGET`), and the public parser also
rejects oversized externally supplied token arrays. Lexical, syntactic and semantic
errors are capped independently at 256 diagnostics plus one explicit
`MM2-E-DIAGNOSTIC-BUDGET` truncation marker. Expression, unary, block, and
`else if` recursion is capped at 128 nesting levels (`MM2-E-SYNTAX-DEPTH`).
All resource errors reject the entire compilation; no partial AST may run.
These limits are compiler safety guards, distinct from runtime step/time limits.

The CLI returns exit code **2** for source encoding/size and token/diagnostic
resource rejection, and **1** for ordinary syntax or type errors, including
syntax nesting errors. Its error output includes the stable diagnostic code.
The new smoke, CoreConsumer, and CLI cases are authored but must not be
reported as PASS until executed with a real .NET SDK.

## Semantic scale and transitive host preflight (RUN000019; native validation pending)

The compiler now bounds **semantic** diagnostics at 256 plus one explicit
`MM2-E-DIAGNOSTIC-BUDGET` marker, just like the lexer and parser. A source
with hundreds of unknown variables cannot generate an unbounded diagnostics
array or execute a partial program. The CLI reports this resource rejection
with exit code 2. Smaller error sets remain fully visible.

Procedure result inference uses a reverse dependency worklist rather than
rescanning every declaration on every pass. Long forward-reference chains
therefore propagate provable return kinds without the previous repeated full
scan. Cyclic/ambiguous result kinds remain unknown and are validated at
runtime. Entry-specific host capability preflight traverses transitive
procedures iteratively, preventing CLR stack exhaustion from long call
chains; actual execution retains its separate 64-frame call-depth guard.

The new smoke, CoreConsumer and CLI cases are authored but not counted as
PASS until a real .NET SDK has executed them.

## Exact integer and cancellation precedence (RUN000020; native validation pending)

Integer-required host arguments (`click`, `move`, `scroll`, `pixel`) must be
finite exact signed 32-bit integers. A fractional or out-of-range numeric
value fails before the host operation, producing an attributed `MM2-E-HOST`
runtime fault. The Core `random(min,max)` built-in reports `MM2-E-TYPE` for
fractional or out-of-range bounds and never silently truncates them.
Malformed host-returned Unicode strings and negative durations also fail
at the public `MacroValue` boundary, without leaking provider exception text.

`MM2-E-CANCELLED` and `MM2-E-TIME-BUDGET` take precedence over a simultaneous
runtime fault or successful cleanup. `MM2-E-CLEANUP` retains precedence when
cleanup itself fails, since held input may remain active. Cancellation checks
also prevent unnecessary subsequent host capability queries during preflight.

## Polling clock stall and run correlation (RUN000021 source; native pending)

`MM2-E-CLOCK-STALLED` is a runtime `Faulted` status for a host monotonic clock
that does not advance during 256 consecutive positive-timeout polling checks.
It prevents a misconfigured virtual clock and immediately returning wait
callback from consuming an unbounded CPU loop. It is distinct from normal
`waituntil(...)=false`, the step budget (`MM2-E-BUDGET`), user cancellation
(`MM2-E-CANCELLED`), and the real-time deadline (`MM2-E-TIME-BUDGET`).
The result retains the expression span and procedure stack. Every runtime
result also exposes a nonempty `RunId` GUID; CLI includes `RunId=<guid>`.
These diagnostics are implemented in source but their new native tests are
**NOT_EXECUTED** until .NET verification.

### Parameterized entry invocation and host action contracts

- `MM2-E-ENTRY`: selected entry name is not a declared `macro`.
- `MM2-E-ENTRY-ARGS`: missing/excess entry values, or values passed without an entry name.
- `MM2-E-ENTRY-ARGTYPE`: host supplied null or `MacroValue.Unit` as an entry argument.
- `MM2-E-CLI-ARG`: CLI typed argument syntax/value is invalid (exit code 2).
- `MM2-E-RESULTTYPE`: host action returned a value instead of unit, or a typed
  provider returned the wrong kind. The fault identifies the provider and command.

These contracts are implemented in source; native build and test evidence must
still be collected before they can be counted as accepted.


## Host quotas (RUN000023; source only, native acceptance pending)

- `MM2-E-HOST-BUDGET` — `BudgetExceeded`; the next external action, function,
  wait or log would exceed `maxHostOperations`. The denied callback is not run.
- `MM2-E-WAIT-BUDGET` — `BudgetExceeded`; the next requested wait or polling
  delay would exceed `maxRequestedWait`. The denied wait is not sent to the host.
- `MM2-E-CLI-ARG` — CLI exit 2 for malformed, duplicate, out-of-range or
  relaxed host quota flags. Flags are validated before reading source.

Host quotas are per-run, and cleanup remains mandatory even on budget faults.
Do not claim these checks passed until the exact SHA builds and runs.

## Runtime host contract (RUN000025 source; native validation pending)

- `MM2-E-HOST-CONTRACT` — `CapabilityMissing`: a reachable registered command
  requires a runtime-host interface absent from the supplied execution host.
  Preflight blocks all effects; runtime also rechecks before the callback.
  Stable provider/command IDs and source span are returned, but no private
  exception message or command arguments are included. This is distinct from
  `MM2-E-CAPABILITY` (permission/capability missing) and
  `MM2-E-CLEANUP-REQUIRED` (resource-release contract missing).

### Standalone MacroExt-shaped event adapter (RUN000026; NOT_EXECUTED)

Missing callback groups produce `MM2-E-CAPABILITY` at preflight before effects.
A callback removed after preflight, invalid key chord, malformed `#RRGGBB`
color or subscriber exception produces redacted `MM2-E-HOST` at invocation;
missing `OnTestOut` produces `MM2-E-HOST-LOG`. Failed held-key release is
`MM2-E-CLEANUP`. These contracts are source-authored and await native tests.

## Live memory budget (RUN000028; native verification pending)

`MM2-E-MEMORY-BUDGET` is a runtime `BudgetExceeded` status, not a compiler
error. It means that the next local/parameter/loop-index reservation or
assignment would exceed the per-run live binding or retained UTF-8 string
byte cap. The host does not receive subsequent effects. Lower the number
of simultaneous locals or release temporary lexical scopes; a caller may
also choose a stricter limit via `maxLiveBindings`/`maxLiveStringBytes`.
It is distinct from `MM2-E-STRING-BUDGET`, which limits the size of an
individual string. No claim of OS-level memory isolation is made.

Multi-capability providers: `MM2-E-CAPABILITY` identifies the first missing required permission, with safe provider/command IDs. The host may revoke any capability between preflight and callback invocation; runtime checks again. See `21_MULTI_CAPABILITY_CONTRACT.md`.

## Provider maintenance cancellation

A run interrupted by `BeginMaintenanceAndCancelAsync` returns
`MacroRunStatus.Cancelled` and `MM2-E-CANCELLED` after its host cleanup.
A run rejected during a maintenance window returns
`MM2-E-CATALOG-MAINTENANCE` without invoking any provider callback.
Cleanup failure remains `MM2-E-CLEANUP` even when maintenance requested
cancellation. See [cooperative shutdown](22_COOPERATIVE_PROVIDER_MAINTENANCE_CANCELLATION.md).

An unsafe cleanup or host lease-release fault quarantines provider mutation
**and all new execution admission**. A new run returns `MacroRunStatus.Faulted`
with `MM2-E-HOST-RECOVERY` before host lease acquisition, capability queries,
callbacks or cleanup; no catalog revision is changed by this denial. Synchronous
cancellation callbacks must drain before maintenance grants an unload permit.
A fault inside a registered cancellation callback is treated as potentially
unsafe host cleanup and latches `UnsafeCleanup` even when maintenance waiting
has been cancelled; future runs return `MM2-E-HOST-RECOVERY` until explicit
host recovery acknowledgement. No host exception text is leaked.
`ActivitySnapshot().UnsafeCleanup` remains true until the host explicitly
acknowledges physical recovery with `AcknowledgeCleanupRecovery()` after all
sessions drain. This acknowledgment is a host responsibility, not a runtime
assumption.


## Ambiguous host lease acquisition (RUN000047 source; native pending)

If `IExecutionSessionLease.TryAcquireSession()` throws, the host might have
reserved a physical resource without returning a disposable lease. Core
returns the existing redacted `MM2-E-HOST-LEASE` fault and now conservatively
latches `CommandRegistry.ActivitySnapshot().UnsafeCleanup`. Subsequent runs
and provider mutations are rejected (`MM2-E-HOST-RECOVERY`) until the host
**physically verifies** cleanup and calls `AcknowledgeCleanupRecovery()` after
all sessions drain. A normal `null` lease return remains `MM2-E-HOST-BUSY`
and does **not** quarantine: it means a known busy/refused acquisition, not
an exception of uncertain ownership. This safety rule applies even if a
caller cancels concurrently with the throwing acquisition.

## RUN000048 — concurrent registry session admission

`MM2-E-SESSION-LIMIT` (`Faulted`): the host-configured `CommandRegistry.ConcurrentSessionLimit` has been reached. The attempt is rejected **before** host capability inspection, callbacks or effects. This is a recoverable admission refusal, not a stale compiled program, a deadline violation or an unsafe-cleanup quarantine. Retry policy/queueing belongs to the application host. A stale catalog continues to return `MM2-E-CATALOG`, an active catalog update `MM2-E-CATALOG-MAINTENANCE`, and unsafe physical cleanup `MM2-E-HOST-RECOVERY`.

### MM2-E-SESSION-QUEUE-LIMIT
An opt-in `MacroExecutionOptions.WaitForCapacity` call could not register another
pending waiter because the registry's host-configured admission-wait limit was
reached. No host command or input was performed; reduce queued concurrency,
use cancellation or a tighter maximum execution duration. This is distinct from
`MM2-E-SESSION-LIMIT`, which is immediate capacity refusal with opt-in waiting disabled.

### MM2-E-ADMISSION-TIMEOUT
An opt-in asynchronous capacity wait exceeded `MacroExecutionOptions.MaxAdmissionWait`
**before acquiring a registry session**. This fault does not invoke the host,
consume a session slot, or quarantine cleanup. It is distinct from the total
run `MM2-E-TIME-BUDGET` and owner `MM2-E-CANCELLED`; the first observed
interruption governs. Configure a shorter queue wait or reduce concurrent
requests. The head of the bounded FIFO admission queue receives capacity first.

## Opt-in host-scoped asynchronous admission (RUN000051; native verification pending)

`MM2-E-HOST-ASYNC-UNSUPPORTED` rejects `WaitForHostCapacity=true` when the
execution host does not implement `IAsyncExecutionSessionLease`. No host
capability query or script effect is attempted. `MM2-E-HOST-BUSY` also denotes
a full host FIFO queue (a normal capacity refusal, not a quarantine).
`MM2-E-HOST-ADMISSION-TIMEOUT` denotes the independent
`MaxHostAdmissionWait` expiring while the host lease is pending; it does not
cancel an already running host callback. Owner cancellation and the overall
execution deadline retain their distinct codes (`MM2-E-CANCELLED` and
`MM2-E-TIME-BUDGET`). A throwing async host acquisition is treated as an
ambiguous physical reservation: `MM2-E-HOST-LEASE`, redacted message and
registry unsafe-cleanup quarantine until verified host-owner recovery.

Opt-in trace events `HostAdmissionRequested`, `HostAdmissionGranted`, and
`HostAdmissionTimedOut` contain no argument values or exception messages.
See [host admission contract](23_HOST_SCOPED_ASYNC_ADMISSION.md).

- `MM2-E-REGISTRY-SHUTDOWN`: the host has permanently closed the
  `CommandRegistry`; no macro callback starts. Use a new registry for a new
  host lifecycle; temporary provider upgrades use maintenance instead.

### Terminal registry cleanup quarantine

`HostRecoveryRequiredException` is a public **host-owner lifecycle** exception,
not a successful shutdown result. `ShutdownAsync` and
`ShutdownAndCancelAsync` leave admission closed but reject unload permission
when `ActivitySnapshot().UnsafeCleanup` is latched (including faults occurring
*while* shutdown waits for the active run to drain). After the external owner
has independently recovered uncertain native resources, it can call
`AcknowledgeTerminalCleanupRecovery()` and retry `ShutdownAsync`.
This acknowledgement never makes the registry runnable again. A new macro
still receives `MM2-E-REGISTRY-SHUTDOWN`, not `MM2-E-HOST-RECOVERY`.

## Complete literal diagnostic code index (RUN000096)

The main table above explains frequent compiler failures. This supplementary
index covers the remaining literal `MM2-E-*` codes found in the current
shipping Core, Automation, Compatibility and CLI C# sources. Some represent
runtime/host failures or proposal refusals rather than compiler diagnostics.
Programs and hosts must branch on the `Code` field, **not** the human-facing
message. A code's presence in the source does not imply a given host supports
that operation. The CI documentation gate checks this index against the
source on every relevant change.

| Code | Meaning / where to investigate |
| --- | --- |
| `MM2-E-ADMISSION-TIMEOUT` | Host admission could not be obtained within the allowed time. |
| `MM2-E-ARGCOUNT` | Invocation argument count does not match its resolved signature. |
| `MM2-E-ARGTYPE` | Invocation argument has a statically invalid kind. |
| `MM2-E-CLOCK` | Host clock could not provide a usable monotonic time. |
| `MM2-E-CONDITION-TYPE` | Conditional expression did not produce bool. |
| `MM2-E-DEPTH` | Maximum nested invocation depth was reached. |
| `MM2-E-HOST-CAPABILITY` | Host capability check rejected an operation. |
| `MM2-E-HOST-RESULT` | Host returned a value incompatible with its descriptor. |
| `MM2-E-IDENTIFIER-BUDGET` | Source identifier exceeded its input-size guard. |
| `MM2-E-LITERAL-BUDGET` | Literal exceeded its input-size guard. |
| `MM2-E-COLLECTION-BUDGET` | Array/dictionary literal or value exceeds the configured element/nesting guard; runtime reports this as `BudgetExceeded`. | Split the data or keep collections within the documented limits. |
| `MM2-E-INDEX` | Array read/write/insert/remove/slice requested an out-of-range index. | Keep reads/writes in `0..length-1`; insert additionally permits `length`. |
| `MM2-E-ARRAY-TYPE` | A runtime array operation received a non-array value of unknown static type. | Pass an array value to array operations. |
| `MM2-E-ARRAY-SORT` | `array_sort` received mixed kinds, nested collections, or another unsupported element kind. | Sort only a homogeneous scalar array. |
| `MM2-E-DICT-TYPE` | A runtime dictionary operation received a non-dictionary value of unknown static type. |
| `MM2-E-KEY` | Direct dictionary indexing requested a key that does not exist; use `dict_get` when a fallback is intended. |
| `MM2-E-LOG-BUDGET` | Runtime log admission exceeded its configured quota. |
| `MM2-E-LOOP` | Loop state or iteration request is not valid. |
| `MM2-E-LOOP-RANGE` | Loop range cannot be safely evaluated. |
| `MM2-E-LOOP-READONLY` | Attempt to write the read-only loop iteration variable. |
| `MM2-E-LOOP-TYPE` | Loop input is not of the required numeric kind. |
| `MM2-E-NAME-DUP` | Duplicate declaration in one namespace or block. |
| `MM2-E-PARAM-DUP` | Duplicate parameter name in one declaration. |
| `MM2-E-REFACTOR-CATALOG-CHANGED` | Atomic command-rename proposal refused: catalog changed. |
| `MM2-E-REFACTOR-CONTRACT-CHANGED` | Atomic command-rename proposal refused: contract changed. |
| `MM2-E-REFACTOR-ID-MISSING` | Atomic command-rename proposal refused: id missing. |
| `MM2-E-REFACTOR-NO-REFERENCES` | Atomic command-rename proposal refused: no references. |
| `MM2-E-REFACTOR-RECOMPILE-FAILED` | Atomic command-rename proposal refused: recompile failed. |
| `MM2-E-REFACTOR-SOURCE-BUDGET` | Atomic command-rename proposal refused: source budget. |
| `MM2-E-REFACTOR-SOURCE-INVALID` | Atomic command-rename proposal refused: source invalid. |
| `MM2-E-REFACTOR-SPAN-MISMATCH` | Atomic command-rename proposal refused: span mismatch. |
| `MM2-E-REFACTOR-UNCHANGED` | Atomic command-rename proposal refused: unchanged. |
| `MM2-E-RESERVED` | Reserved language name cannot be used for this declaration. |
| `MM2-E-RUNTIME` | Interpreter reported a controlled execution fault. |
| `MM2-E-SESSION-QUEUE-LIMIT` | Session admission queue has reached its bound. |
| `MM2-E-UNARY-TYPE` | Unary operator received an incompatible operand. |
| `MM2-E-UNKNOWN` | Unresolved symbol, command, function or declaration. |
| `MM2-E-UNKNOWN-COMMAND` | Action name is not registered in the compilation catalog. |
| `MM2-E-UNKNOWN-FUNCTION` | Function name is not registered in the compilation catalog. |
| `MM2-E-UNKNOWN-MACRO` | Requested macro or procedure name is not defined. |
| `MM2-E-WAIT` | Wait request failed validation or execution. |
| `MM2-E-WAIT-TYPE` | A wait operand is not a duration. |
| `MM2-E-WAITUNTIL-TYPE` | A waituntil condition/argument is of the wrong kind. |

## Other shipped runtime and catalog diagnostics (RUN000096)

The codes in this table are not restricted to compilation. Their meaning is
bounded by the public runtime/registry contract. Inspect status, source span,
provider identity and the current host capabilities without relying on
exception text (host exception details are intentionally redacted).

| Code | Trigger / recommended action |
| --- | --- |
| `MM2-E-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-CANCELLED` | Execution cancelled; await cleanup before disposing input adapters. |
| `MM2-E-CAPABILITY` | Host lacks a required capability; configure the host or disable that feature. |
| `MM2-E-CATALOG` | Catalog revision, maintenance or lifecycle mismatch; refresh immutable snapshot and retry safely. |
| `MM2-E-CATALOG-MAINTENANCE` | Catalog revision, maintenance or lifecycle mismatch; refresh immutable snapshot and retry safely. |
| `MM2-E-CLEANUP` | Input cleanup not available or failed; host must quarantine or recover held resources. |
| `MM2-E-CLEANUP-REQUIRED` | Input cleanup not available or failed; host must quarantine or recover held resources. |
| `MM2-E-CLI-ARG` | Invalid standalone CLI option; review supported flags and entry arguments. |
| `MM2-E-CLOCK-STALLED` | Clock cannot provide required monotonic progress; use a correct host clock. |
| `MM2-E-DIAGNOSTIC-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-ENTRY` | Entry point or arguments invalid; supply a defined macro with compatible positional arguments. |
| `MM2-E-ENTRY-ARGS` | Entry point or arguments invalid; supply a defined macro with compatible positional arguments. |
| `MM2-E-ENTRY-ARGTYPE` | Entry point or arguments invalid; supply a defined macro with compatible positional arguments. |
| `MM2-E-HOST` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-ADMISSION-TIMEOUT` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-ASYNC-UNSUPPORTED` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-HOST-BUSY` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-CONTRACT` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-LEASE` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-LOG` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-RECOVERY` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-HOST-WAIT` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-LEGACY-ROUTE` | Legacy XML routed away from new compiler; execute using owner-host legacy engine. |
| `MM2-E-MEMORY-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-PREFLIGHT` | Host contract or admission failed; check mock-host capability/interface and controlled error fields. |
| `MM2-E-REGISTRY-SHUTDOWN` | Catalog revision, maintenance or lifecycle mismatch; refresh immutable snapshot and retry safely. |
| `MM2-E-RESULTTYPE` | Value incompatible with required result or operand kind; verify types and host contracts. |
| `MM2-E-SESSION-LIMIT` | Admission denied or expired; release active sessions or provide capacity. |
| `MM2-E-SOURCE-IO` | Controlled execution or validation error; inspect stable code, source span and provided context. |
| `MM2-E-STRING-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-SYNTAX-DEPTH` | Compiler limit reached; simplify or split source input. |
| `MM2-E-TIME-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-TOKEN-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
| `MM2-E-TYPE` | Value incompatible with required result or operand kind; verify types and host contracts. |
| `MM2-E-WAIT-BUDGET` | Configured source, memory, time or host-operation budget exceeded; reduce work or adjust permitted limits. |
