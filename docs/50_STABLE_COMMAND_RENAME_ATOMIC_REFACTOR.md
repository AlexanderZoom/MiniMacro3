# Stable external command rename — atomic editor API (RUN000095)

`MiniMacro2.Core.Semantics.ExternalCommandRenamer.Propose` supports the `CMP-07`
source-refactor contract independently of FastFingers, Automation or any GUI.
This is an opt-in **proposal**, not a write to files or a registry mutation.

## Integration

A host/application retains the current registry and creates a **staging registry**
containing its proposed updated provider exports. The stable `ProviderId`,
`CommandId` and `CommandKind` identify the renamed export. The new registry
must declare its *new* `SourceName`; both catalogs must agree on version,
argument count/types, result type, capabilities, host-interface requirements,
cleanup and effect contracts. Only help text and the name can differ.

```csharp
var result = ExternalCommandRenamer.Propose(
    originalSource, oldRegistry, stagingRegistry,
    "example.audio", "play", CommandKind.Action);
if (result.Success)
{
    // The returned source has already compiled against the staging catalog.
    // The application must still coordinate catalog maintenance and commit the
    // source/registry changes itself, with optimistic revision verification.
    string candidate = result.Source!;
    var compiled = result.Compilation!.Program!;
}
else
{
    // Show result.RejectionCode; do NOT write a partial source or change catalog.
}
```

The helper first compiles the entire original source against `oldRegistry`,
locates the exact AST-bound external action/function call identifiers, and
replaces those UTF-16 spans in one linear-time ordered pass. It **never performs a text
search-and-replace**: string literals, comments, unrelated identifiers,
`run` user procedure names, local variables, declaration names and other
providers' exports remain unmodified. Newline style, quoting and unedited
source bytes are preserved. All modifications are made in a temporary string.
The helper then recompiles the **entire** candidate against `stagingRegistry`,
and checks that neither catalog revision changed during the proposal.
It returns `Success=true` only if all checks succeed.

On any rejection `Source` and `Compilation` are both `null`, `Replacements=0`,
and `RejectionCode` explains the non-commit. Stable codes:

- `MM2-E-REFACTOR-SOURCE-INVALID`: original source has compiler diagnostics.
- `MM2-E-REFACTOR-ID-MISSING`: stable provider/command/kind missing in either catalog.
- `MM2-E-REFACTOR-CONTRACT-CHANGED`: renaming changes contract beyond the source name.
- `MM2-E-REFACTOR-UNCHANGED`: both exports have the same source name.
- `MM2-E-REFACTOR-NO-REFERENCES`: valid source does not use the selected export.
- `MM2-E-REFACTOR-SOURCE-BUDGET`: proposed source exceeds the 4 MiB limit.
- `MM2-E-REFACTOR-SPAN-MISMATCH`: parser source range cannot be safely edited.
- `MM2-E-REFACTOR-RECOMPILE-FAILED`: changed source fails full compilation.
- `MM2-E-REFACTOR-CATALOG-CHANGED`: catalog revisions changed during the proposal.

Application-level **persistence transactions**, atomic two-file commits, UI
undo/redo, filesystem durability, and FastFingers's plugin management remain
outside Core. In particular, accepting a candidate is not itself a provider
update: host must acquire the existing maintenance gate, atomically commit its
new catalog and corresponding source document(s), and discard/rebuild stale
compiled programs. The runtime will reject a catalog mismatch on execution.

## Verified scope / explicit limitations

RUN000095 tests exercise both action and function renames, nested procedure
arguments/conditions, CRLF, strings, comments, full execution through the
new registry, stable identity rejection, changed capability/version, target
name collision, no-reference and invalid original source. CoreConsumer links
**only MiniMacro2.Core**. No legacy DLL co-load or UI integration is implied.
The exact SHA must pass .NET CI before this becomes acceptance evidence.
