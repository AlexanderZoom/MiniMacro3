# MiniMacro2 lexical conformance and adversarial diagnostic boundaries (RUN000089)

This describes the exact independent `MiniMacro2.Core` lexical behavior. It does
not add language syntax or an Automation dependency.

## Duration suffixes and bounded failures

Only `ms`, `s`, and `min` are valid suffixes. The decimal coefficient is parsed
without binary floating-point rounding before producing millisecond-resolution
`TimeSpan`. `0ms`, `1.5s`, and `1min` are valid; unknown suffixes and values above
the representable duration range fail compilation as `MM2-E-DURATION`.

The lexer scans a malformed alphabetic suffix to consume the complete token but
never allocates or prints more than three unit characters. Unknown suffix errors
use the fixed text `Unknown duration suffix`. A 100,000-letter invalid suffix is
one bounded diagnostic, not a second source or a log of the user's input. The
source and token budgets still apply independently.

Unrecognized source characters are emitted as **printable Unicode code-point
labels** (for example `Unexpected character U+0000`), not embedded raw control
bytes. The original 1-based `SourceSpan` line and column and UTF-16 offset remain
available to a caller for its editor highlights.

## Acceptance mapping and independent execution

The positive and negative Smoke tests `LexicalConformanceBoundaryTests` exercise
LEX-03, LEX-04, LEX-05, LEX-06 and LEX-08: duration units/overflow, literal
comments, ASCII identifier case/underscore/bad leading digit/Unicode names,
source-location errors, suppressed effects on compile failure, mixed whitespace,
multiline parentheses and semicolon rejection. `AstLexicalSpanConformanceTests`
validates source coordinates, bounds, exact token text and the public AST
anchors/extents over declarations, blocks, calls, conditions, loops and
expressions (LEX-07). Neither suite invents compatibility with arbitrary
external parsers.

The independent `MiniMacro2.CoreConsumer` fixture constructs tokens through the
public Lexer API, compiles and runs a multiline script using only Core, and
verifies that malformed user input cannot produce large diagnostics.

`scripts/ci-dotnet.sh` additionally asserts a malicious duration file exits the
CLI with code **1**, prints `MM2-E-DURATION` without including the 10,000-character
suffix, and emits no earlier `log` side effect. This matters because a `PASS`
from a source-only audit cannot replace a real .NET 8 executable run.

## Compatibility and limits

Existing valid source text and token values are unchanged. Error code
`MM2-E-DURATION` and `MM2-E-LEX` remain stable; only invalid-input messages are
sanitized. This is not a sandbox against a malicious in-process host and does
not guarantee termination of external host callbacks. Acceptance DONE requires
executed evidence on the exact SHA: unexecuted test definitions stay pending.
