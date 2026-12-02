# Capability preflight and provably unreachable commands

The independent Core compiler binds and validates **all** source commands, including commands in unreachable code. Unknown providers, invalid signatures and invalid syntax therefore remain compile errors.

At run admission, Core checks host capabilities before any effects. The preflight command walk is conservative: it does **not** evaluate conditions, call providers, read mutable locals, or execute user expressions. It can omit a command only when ordinary language control flow proves it cannot run:

- Statements following an unconditional `return`, `break`, or `continue` in the same block.
- Statements following an `if/else` where both branches terminate; branches excluded by provable boolean identities (including nested `not`, `and`, `or`), pure literal equality and finite numeric comparisons.
- Bodies of `while` with a provably false condition, `repeat` with a finite constant-zero arithmetic count, and constant descending `for` ranges.
- Code following a `while`, `repeat` or `for` loop **only when** the loop is proven to enter at least once with a runtime-valid bound and every reachable body path returns from the procedure. Mixed exits (`break`, `continue`, or fallthrough), dynamic or invalid iteration counts do not justify this proof; even conditional `break`/`continue` hidden inside nested `if` are accounted for.
- Right operands skipped by a literal `false and ...` or `true or ...`.
- Procedures that are not reachable through the selected entry point.

For identities such as `dynamic() and false` or `dynamic() or true`, the result is fixed but the left-hand call **still executes** and retains its own capability requirement. The analysis never folds a divide-by-zero, nonfinite numeric expression, or provider call into a numeric value. Unknown or dynamic conditions are **not** evaluated speculatively: both branches, possible loop bodies, and possible short-circuit right operands are checked. A reachable missing capability still rejects the run before `log`, keyboard, mouse, or provider effects. Runtime checks the capability again immediately before each provider invocation, protecting against changes after preflight.

This is a conservative admission improvement, **not** dead-code elimination and not a substitute for the host's permission checks, cooperative cancellation or cleanup. A registered command with a missing runtime capability can be compiled; it fails at preflight only when reachable.

The same syntax-only flow facts are used by static type joins and value-return analysis, so `if true`, `while false`, `repeat 0`, and descending literal `for` ranges do not make provably impossible assignments or returns appear reachable. This increases compile-time type precision without executing a user predicate.

Executable cases: `HostReachabilityTests` and `StaticFlowTypingTests` (positive and negative, including side-effect-free preflight, missing capability before effects, and return-type diagnostics). These tests require a real .NET run before their acceptance status can be marked PASS.

## Pure constant expressions and absorbing boolean operands

Preflight can now prove the outcome of bounded, side-effect-free expressions
made from literal values, numeric arithmetic (`+`, `-`, `*`, `/`, `%`), unary
`-`/`not`, equality and numeric/duration comparisons, and boolean `and`/`or`.
For example, `if 2 < 3`, `while 3 < 2 or false`, `repeat 4 - 4`, and
`for i in 2 + 2..3` have statically known reachability. String equality is
ordinal and uses the same value semantics as runtime. String concatenation is
**not** precomputed, to avoid bypassing the runtime string budget.

An absorbing right operand (`dynamic_predicate() and false`, or
`dynamic_predicate() or true`) proves the final boolean value **without**
removing evaluation of the left operand. Its provider/capability requirements
remain in preflight, and the callback still executes once at runtime. In
contrast, `false and provider_predicate()` and `true or provider_predicate()`
never evaluate the right operand and do not require its capability. A dynamic
condition with no provable result still requires all potentially reachable
capabilities. Constant evaluation never invokes a plugin, user procedure, or
host API.

A faulting expression (such as `1 / 0`) or an expression beyond the bounded
proof depth is treated as **unknown**, not assumed to be false or true.
Compile-time syntax, type and command binding still validate every branch,
even when its runtime effects are provably unreachable. Static reachability
never replaces runtime execution limits or the host's authorization checks.

The extended `HostReachabilityTests`, `StaticFlowTypingTests`, independent
`CoreConsumerFlowChecks` and positive/negative CLI checks are executable
regressions. Their presence in source is not a native test PASS until the
corresponding exact commit SHA is built and executed with a .NET SDK.

## Guaranteed return from a compulsory loop

Static analysis distinguishes **normal**, **return**, **break** and **continue** exits along each reachable path and joins unknown `if/else` alternatives. A loop may make its successor unreachable only when its input proves at least one valid iteration (`while true`, `repeat` with an integer 1..1,000,000, or a constant ascending `for` with endpoints within ±1,000,000) **and** all reachable paths through the body return. This also applies to nested loops and already-proven boolean conditions.

Examples:

```mm2
repeat 2 { return }               # following statements cannot run
for i in 1..2 { return }          # following statements cannot run
while true { if flag() { return } else { return } }
repeat n { return }               # n is dynamic: following code remains reachable
repeat 1 { if flag() { break } else { return } }  # break may fall through
```

The proof is shared by capability preflight, flow-sensitive type joining, procedure result inference and reachable-value-return checking. Unknown conditions are never evaluated by the compiler, and every statement is still semantically validated even when unreachable at runtime. The runtime remains authoritative for loop ranges, errors, cancellation and resource budgets.

Regression suites: `GuaranteedLoopFlowTests` (30 positive/negative and mock-host E2E cases), independent `CoreConsumerSyntaxChecks`, and the CLI compulsory-loop gate. Mark them PASS only after executing with the real .NET SDK.
