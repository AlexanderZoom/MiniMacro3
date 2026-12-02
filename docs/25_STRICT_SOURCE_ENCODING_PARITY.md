# Strict source encoding parity — source-authored RUN000058

The two public compiler entry points accept different representations:

- `MacroCompiler.CompileUtf8(byte[], registry, file)` strictly decodes UTF-8,
  accepts an optional leading UTF-8 BOM and rejects malformed byte sequences.
- `MacroCompiler.Compile(string, registry, file)` receives UTF-16 code units.
  It rejects an unpaired high/low surrogate anywhere in the source, including
  comments and string literals. A valid surrogate pair remains valid Unicode.

Both entry points report `MM2-E-SOURCE-ENCODING` with `Span.File`, a 1-based
line/column and a zero-based UTF-16 offset. The string entry point now locates
**the first malformed code unit** instead of always returning line 1, column 1.
CR, LF and CRLF count as one line break, while a supplementary Unicode scalar
counts as two UTF-16 columns. BOM is included in the offset and column
conventions already used by `Lexer`.

The 4 MiB source cap is measured in UTF-8 bytes. The string API rejects an
input longer than 4 MiB UTF-16 code units before encoding: a valid UTF-8
encoding cannot occupy fewer bytes than the number of UTF-16 code units.
Sources within this conservative precheck are still measured by strict UTF-8
byte count, so non-ASCII input cannot bypass the byte budget. Oversized input
reports `MM2-E-SOURCE-BUDGET` before any AST or executable program is created.

The lexer also checks `\uXXXX` string escapes. Valid high/low surrogate
escape pairs decode into the same string as raw Unicode. An orphan high or low
surrogate, invalid hex escape or unsupported escape reports `MM2-E-STRING` at
the original backslash, not the opening quote. Recovery consumes the malformed
literal without treating its interior as executable statements.

`MM2-E-SOURCE-ENCODING` and `MM2-E-SOURCE-BUDGET` are compilation failures:
there is no partial executable program and therefore no host effect. CLI
sources use the strict **byte** entry point and return exit code 2 for these
failures. No BOM or UTF-16 auto-detection is performed by the CLI.

New verification surfaces: Smoke direct-string invalid high/low surrogates,
malformed comment, valid emoji parity with byte API, oversized source; a
Core-only C# consumer reproduces invalid-source spans and valid traces; the
Linux CLI script checks malformed UTF-8 after CRLF and supplementary text with
exact line/column and exit code. These checks are **NOT_EXECUTED** until a
native .NET SDK run against this exact commit succeeds. Static audit alone
must not be presented as proof of their runtime behavior.
