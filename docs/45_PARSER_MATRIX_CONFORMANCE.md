# PAR-01–PAR-12: public parser conformance and execution boundaries

This chapter records the executable parser acceptance package. MiniMacro2's
`ScriptParser` constructs a syntax tree; `MacroCompiler` validates semantic
contracts and refuses executable output if any syntax/semantic errors remain.
This distinction is intentional: syntax recovery is for tooling, **not** partial
execution of an invalid script.

## Language and acceptance behaviors

| ID | Positive behavior | Negative behavior |
| --- | --- | --- |
| PAR-01 | Implicit script and named entry remain independently executable | Selecting a named entry never executes implicit top-level statements |
| PAR-02 | `macro` / `proc`, omitted or empty parentheses and forward calls | Duplicate or nested declarations reject before effects |
| PAR-03 | Required arguments precede literal defaults, defaults bind per call | Duplicate, computed or out-of-order defaults fail |
| PAR-04 | `run Name` and `run Name(args)` invoke user declarations | Unknown run target and `run` inside expression reject |
| PAR-05 | Nested `if / else if / else`, including empty branches | Stray `else` or missing closing brace reject |
| PAR-06 | `while` and `repeat` execute complete blocks with local scope | Missing condition or block fails syntactically |
| PAR-07 | `for i in start..end` includes both endpoints | Missing `in` or `..` fails syntactically |
| PAR-08 | Numeric/boolean precedence, parentheses and quoted literals | Trailing operator or chained comparisons reject |
| PAR-09 | `break`/`continue` within nested loop contexts | Outside-loop jumps reject at compile time |
| PAR-10 | Optional `return` value; early return from implicit script | Unit-only procedure cannot supply expression result |
| PAR-11 | Multiple malformed statements recover into a useful AST | Compilation fails as a whole; no partial program executes |
| PAR-12 | Inline braces and `} else {` / empty blocks | Extra or absent closing braces reject |

Smoke `ParserMatrixConformanceTests` exercises all twelve IDs through
public lex/parse/compile/run APIs, including negative compiler gates.
`CoreConsumerParserMatrixChecks` verifies those APIs from a separate executable
referencing **only** `MiniMacro2.Core`. `scripts/ci-dotnet.sh` also exercises CLI
acceptance: a correct inline declaration and invocation, then two independent
syntax faults following a logging statement that must not execute.

The 76-ID normative baseline `/MiniMacro2/06_ACCEPTANCE_MATRIX_v1.3.csv` is
immutable. A specific PAR entry may be marked DONE in the evidence-bearing
RUN ledger **only after** the complete positive/negative suite and independent
consumer/CLI have actually executed successfully on the exact Git commit.
The presence of tests and this documentation alone is NOT evidence of PASS.

No FastFingers executable, Windows GUI, real input device or additional plugin
loader is necessary for these pure parser/runtime acceptance cases.
