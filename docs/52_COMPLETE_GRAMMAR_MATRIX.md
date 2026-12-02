# MiniMacro2 — complete language grammar: executable coverage contract (RUN000097)

The **implemented** language grammar uses explicit line breaks, braces and positional
arguments. The table below is bound to `GrammarCompletenessTests.cs` and the AST
in `MiniMacro2.Core.Syntax`; the .NET test independently enumerates all concrete
public `Statement` and `Expression` subclasses. Any new AST form without an
executable fixture causes the acceptance test to fail.

| Concrete statement | Syntax | Contract |
| --- | --- | --- |
| `BlockStatement` | `{ statements }`, top-level implicit script | lexical scope, empty blocks |
| `VariableStatement` | `local name = expr`, `const name = expr`, `name = expr`, `name += expr` (`-= *= /= %=` likewise) | mutable/read-only declaration or scalar assignment using existing binary semantics |
| `IndexedAssignmentStatement` | `array[index] = expr`, `dictionary["key"] = expr`, mixed nested paths | immutable collection-path replacement and root rebinding |
| `ActionStatement` | `log "text"`, `log(text(value))`, `key "F1"` | bare and parenthesized host action |
| `RunStatement` | `run Work(1)`, `run Work` | named call as statement, not expression |
| `ReturnStatement` | `return expr`, `return` | value vs unit return |
| `ExitStatement` | built-in `exit` / `exit()`; legacy `exit args` when an external action owns the name | global run termination with cleanup, or compatibility dispatch to the pre-existing provider action |
| `TryStatement` | `try { } catch { } finally { }` or `catch (code, message) { }` (catch and/or finally required) | contextual `try {` syntax; optional catch-local safe code/message strings; catches only recoverable language/data faults; finally cannot suppress global exit or safety cancellation |
| `SwitchStatement` | `switch expr { case value { } ... default { } }` | selector once; ordered strict equality; first match only; optional final default; no fallthrough; contextual control names |
| `IfStatement` | `if bool { } else if bool { } else { }` | explicit boolean, nested branches |
| `LoopStatement` | `while expr {}`, `repeat count {}`, `for i in low..high {}`, `for item in array {}` | bounded/scoped loops and zero-copy iteration over immutable array values |
| `JumpStatement` | `break`, `continue` | only inside loops |

Declarations: `macro Name {}`, `macro Name(params) {}`, `proc Name {}`,
`proc Name(params) {}`; `required` parameters precede `default = literal`
parameters. Default expressions must be compile-time literals, not calculations.
Declarations occur only at file scope. Named macro execution is explicitly
selected by the caller, never auto-started by a declaration.

| Concrete expression | Syntax | Contract |
| --- | --- | --- |
| `LiteralExpression` | `3`, `-2`, `'string'`, `"string"`, `true`, `false`, `50ms`, `1.5s`, `2min` | distinct finite number, bool, string, duration |
| `ArrayExpression` | `[]`, `[1, "x"]`, `[[1], [2]]` | ordered immutable heterogeneous collection; zero-based |
| `DictionaryExpression` | `{}`, `{"x": 1}`, `{"items": [1,2]}` | immutable string-keyed collection; duplicate literal keys rejected |
| `IndexExpression` | `array[0]`, `dictionary["key"]`, mixed nested paths | array indices are exact integers; dictionary indices are strings |
| `NameExpression` | `count` | scoped local/parameter name |
| `UnaryExpression` | `-number`, `not bool` | no truthy coercion |
| `BinaryExpression` | `+ - * / %`, `== != < <= > >=`, `and or` | precedence, type restrictions, short-circuit |
| `CallExpression` | `text(count)`, `Work(2)` | built-in or bound user/external function |

**Exact operator tokens**: `+`, `-`, `*`, `/`, `%`, `==`, `!=`, `<`, `<=`, `>`, `>=`, `and`, `or`, `not`.

**Expression precedence (low to high)**: `or`, `and`, equality `== !=`,
ordering `< <= > >=`, addition `+ -`, multiplication `* / %`, unary
`- not`, primary/grouped expressions, function calls, and postfix collection indexing `expression[index]`. Comparisons cannot be
chained (`1 < 2 < 3` is invalid). `and` and `or` short-circuit. There are no
user-defined objects or `null` values. Arrays and string-keyed dictionaries are immutable values; indexed assignment
creates a replacement collection value and rebinds the named root variable. Action invocations must be top-level
statements within a block, not expressions; function calls need parentheses.
`return` exits the current declaration; `exit` terminates the entire active
run and still passes through runtime cleanup. For backward compatibility, an
existing external action named `exit` retains statement-form precedence and
its argument contract; otherwise only the zero-argument built-in form is valid.

**Token boundaries:** UTF-8 (optional BOM), LF/CRLF/CR, comments `#` or `//`
outside quoted strings, ASCII case-sensitive identifiers, line-delimited
statements, no `;`, no `GOTO`, imports, events, `async` or classes.
Duration tokens require units (`ms`, `s`, `min`). Numeric `for` uses inclusive `..`;
`for name in array` iterates array elements in order.
Strings support escapes documented in `docs/01_LANGUAGE_SPEC.md`.
Host/Automation actions are resolved in the command catalog; they do not
extend the parser grammar. `try`, `catch`, `finally`, `switch`, `case`,
`default` and declaration-form `const` are contextual: only their structural
control positions start language constructs, so pre-existing provider/local names
remain valid elsewhere.

**Native evidence:** `GrammarCompletenessTests` compares all current concrete
AST subclasses, operators and statement variants to a parse/execute fixture,
then rejects invalid constructs before any host callback. A source-backed
`tools/check_documentation.py` gate verifies that the two tables above include
all concrete statement/expression types in the shipped AST. This is a
headless language grammar completeness gate, **not** a native Windows/DPI or
legacy-engine compatibility test.

**Headless authorization gate:** `tools/check_headless.py` checks production
source and CI for interactive prompts, desktop dialogs, suppressed warnings,
privilege acquisition, and the read-only bounded Linux runner. It includes
negative controls verifying each forbidden primitive is detected. The native
`HeadlessPolicyAcceptanceTests` prove an unavailable capability stops execution
before earlier host effects, and an explicitly authorized capability executes
without prompting. These tests do not bypass the owning application policy.
