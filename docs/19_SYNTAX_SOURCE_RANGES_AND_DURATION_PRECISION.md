# Syntax source ranges and exact duration literals

MiniMacro2.Core exposes two complementary source locations on parsed expressions and
statements. `Span` remains the diagnostic anchor (the operator, keyword or action
name); `Extent` is the complete UTF-16 source range. `SourceSpan.Offset` and
`SourceSpan.Length` are offsets in the original .NET `string`, not UTF-8 byte
indices. `Line` and `Column` are one-based; CRLF is one line break occupying two
UTF-16 code units. A leading UTF-8 BOM occupies one code unit if the caller
supplies it in the decoded string.

`Statement.Extent` includes nested braces, an `else`/`else if` branch, and
closing call parentheses where present. `BlockStatement.Extent` includes both
braces; `NamedBlock.Extent` covers the entire declaration. `Parameter.Extent`
includes the default expression when present. `ScriptDocument.Script.Extent`
covers the first through last top-level executable statement, excluding trailing
line breaks; an empty script has the EOF anchor. Existing `Span` anchors and
runtime diagnostic locations are unchanged. An editor may use `Extent` for
selection and `Span` for error underlining.

Unclosed parentheses report `MM2-E-LEX-PAREN` at the unmatched **opening**
parenthesis, not the end of the file. Unexpected closing parentheses report at
the closing character. Invalid input is rejected by the compiler before any
script action can execute.

Duration suffixes `ms`, `s` and `min` are converted with exact base-10 integer
arithmetic. Fractional milliseconds are rounded to the nearest whole
millisecond, with exact halves rounded away from zero. The conversion does not
pass through `double` or fixed-precision `decimal`; very long decimal fractions
therefore cannot spuriously cross a half-millisecond boundary. Durations whose
rounded value exceeds the maximum representable whole millisecond of
`TimeSpan` produce `MM2-E-DURATION` without an overflow exception. This does
not alter ordinary numeric literals, which retain the language's finite
`double` semantics.

## Independent verification

The executable `SourceRangeAcceptanceTests` and `SyntaxIntegrationAcceptanceTests`
exercise positive/negative lexical, parser, entry-isolation, control-flow,
return, error-recovery, source-position and overflow scenarios. The separate
`MiniMacro2.CoreConsumer` checks the public AST and diagnostic contract without
referencing Automation. `scripts/ci-dotnet.sh` checks CLI exit codes for an
unclosed parenthesis and exact duration rounding. Native PASS is valid only for
the exact GitHub SHA on which those checks actually ran; a source checkpoint
alone is not evidence of a successful build or test.

## TimeSpan.MaxValue boundary and offline regression

The greatest nonnegative duration accepted by the language is **922337203685477ms**
(`9223372036854770000` ticks). `TimeSpan.MaxValue` holds `9223372036854775807`
ticks, so there are 5807 ticks above the largest *whole-millisecond* value;
those sub-millisecond ticks cannot be expressed as MiniMacro2 durations.
Consequently `922337203685478ms` and `922337203685477.5ms` are overflow
errors, while `922337203685477.499999ms` remains valid. The original
RUN000036 boundary smoke fixture used a value 1000 times smaller than the
true maximum; the failed CI run `38646412552` revealed the fixture error.
This is independently cross-checked in `SourceRangeAcceptanceTests` and
`LanguageEdgeIntegrationTests`, including mock-host execution, resource
budget denial before external effects, and native CI of the final SHA.

Procedure return-type inference also discards returns following an unconditional
`break`/`continue` in the same block. Such dead statements must not distort
type inference at a caller, even though the runtime already terminates that path.
