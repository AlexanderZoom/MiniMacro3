# MiniMacro2 compatibility — explicit engine routing and conservative migration (RUN000094)

`MiniMacro2.Compatibility` (`netstandard2.0`) is a separate public assembly that depends only on
`MiniMacro2.Core`. It does **not** load the historical `MiniMacro.dll` or FastFingers and
cannot run old scripts itself. A owning application must supply both routing delegates.

## Engine selection / XML fidelity

- `MacroEngineRouter.Select(null | "" | "legacy" | "1")` -> Legacy, **always**.
- Explicit `"minimacro2" | "2"` -> MiniMacro2; any unknown spelling/version fails closed.
- `VersionedMacroDocument.FromStoredXml(byte[], recordEngineVersion?)` reads the complete XML
  with prohibited DTD, disabled external entity resolution, a 1 MiB byte budget and a
  character budget. It reads **only root** `engine` and `engineVersion` markers and rejects
  contradictions with each other or with record metadata. The original XML bytes are
  cloned on input/output, never reserialized or silently migrated.
- XML selected as MiniMacro2 is **still XML**, *not* a MiniMacro2 script. The host must
  extract a genuinely versioned modern script. `CompileModern` deliberately rejects any
  stored XML, even one with an explicit v2 marker.
- `MacroDocumentDispatcher.DispatchAsync` invokes exactly one host-supplied delegate.
  A Legacy document goes exclusively to the Legacy delegate with its byte-preserved XML;
  a modern source goes exclusively to the modern delegate. Cancellation before dispatch
  invokes neither. The host is responsible for implementing and testing the old engine.
- The separate `MiniMacro2.Cli` remains a v2 **text** runner and now rejects `.xml`
  with exit 2 and `MM2-E-LEGACY-ROUTE`, before reading/compiling it.

## Migration must be explicit, not automatic

`LegacyMigrationReview.Analyze(legacyMain)` returns a line-numbered, code-only issue list
and an **inaccessible** partial candidate on any problem. Its deliberately tiny safe
subset is unambiguous `WAIT` with a single unsigned millisecond duration <= 86,400,000,
and `KEYPRESS F1..F12`, with no expressions, ranges, comments or arguments. Even when
analysis is clean, `CreateModernCopy(true)` is required: `false` throws. The generated
script is a **new source**, not an edit of the legacy XML; downstream compile/runtime
checks and host key mappings are still mandatory.

Reject rather than speculate on `LABEL/GOTO`, modal `MSGBOX`/`OPENDIALOG`,
legacy `VAR/STR` global variables, `MOUSEMOVE/MOUSECLICK/PIXEL` DPI/button
semantics, Screen Rule `SR`, wait ranges, unknown commands, unsupported key
chords, overflow, incomplete syntax, an empty candidate, and sources >65,536
characters. There is no automatic conversion of `SR name command` to `rule(name)`.

## Verification boundary

Smoke: positive and negative routing, XML preservation, opt-in migration,
real Core compile/run of a migrated candidate against a mock host, malformed XML,
DTD, version contradictions, oversize limits and cancellation. CI also runs a
negative CLI legacy-XML gate. `CMP-04` cannot be declared fully accepted without
co-loading the genuine legacy binary; `CMP-05/06` require real legacy corpus and
trace equivalence; `CMP-07` requires atomic refactoring against real host bindings.
This library is a safety routing seam, not a legacy behavior emulator.
