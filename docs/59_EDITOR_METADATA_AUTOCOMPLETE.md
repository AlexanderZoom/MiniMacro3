# MiniMacro2 editor metadata and autocomplete contract

## Purpose

MiniMacro2 exposes editor/help metadata without putting UI code into Core and
without executing provider callbacks. The editor must use the same immutable
`CommandCatalog` that represents the commands actually registered for the
owning application.

The public entry points are:

- `LanguageEditorCatalog.Core` — built-in syntax and functions;
- `LanguageEditorCatalog.Create(CommandCatalog)` — core metadata plus the
  commands visible in that catalog;
- `CommandDescriptor.EditorMetadata` — optional rich provider metadata;
- `CommandDescriptor.WithEditorMetadata(CommandEditorMetadata)` — immutable
  opt-in enrichment for plugins/providers.

All of these APIs are in `MiniMacro2.Core` and remain host/Windows/UI neutral.

## Completion item fields

`EditorCompletionItem` supplies:

| Field | Meaning |
| --- | --- |
| `Id` | stable source for UI identity: core syntax/function or provider identity |
| `Trigger` | case-sensitive text used to match completion input |
| `Kind` | syntax, built-in function, provider action or provider function |
| `Description` | concise behavioral help |
| `Syntax` | exact human-readable call/statement shape |
| `InsertText` | plain MiniMacro2 source to insert at the caret |
| `Example` | valid MiniMacro2 source showing real use |
| `ProviderId` | empty for Core; stable provider id for external commands |
| `IsFallbackBuiltin` | true for compatibility-preserving built-ins that an external function may shadow |

`InsertText` deliberately contains no editor-specific placeholder syntax.
AvalonEdit, Visual Studio-like editors and simple text boxes can all insert it
verbatim.

## Provider metadata

Bundled Automation, Shared Data and Storage descriptors ship exact
`CommandEditorMetadata`. Their examples are executable Smoke fixtures.

A third-party provider can enrich an existing descriptor without changing the
parser or registry protocol:

```csharp
var descriptor = new CommandDescriptor(
    "example.audio", "1", "play", "audio_play",
    CommandKind.Action, 1, 1, "audio",
    (args, token) => PlayAsync(args[0].AsString(), token),
    "Play a named audio sample",
    new[] { MacroValueKind.String })
    .WithEditorMetadata(new CommandEditorMetadata(
        "audio_play sampleName",
        "audio_play \"alert.wav\"",
        "audio_play \"alert.wav\"\n"));

registry.Register(descriptor);
```

The old constructors are unchanged. A legacy descriptor without rich metadata
still appears in `LanguageEditorCatalog.Create`; Core derives a bounded,
syntactically valid fallback from command kind, arity and declared argument
types. This preserves old plugins while allowing new plugins to provide exact
templates.

## Precedence

Extended math/string/regex/time built-ins are compatibility-preserving
fallbacks. If the catalog contains an external function with the same source
name, `LanguageEditorCatalog.Create` omits the shadowed built-in item and
returns the provider item, matching runtime resolution.

User `proc` names are source-local rather than catalog metadata. An editor
should merge its parsed procedure symbols separately (for example after
`run`) and preserve normal lexical/source resolution.

## Completion filtering

The catalog is deliberately context-neutral. The owning editor decides what is
valid at a caret:

- statement start: language statement items + provider actions;
- expression: built-in functions + provider functions;
- after `run`: source-local proc/macro symbols;
- restricted host sections: filter according to that application's existing
  section policy instead of exposing commands that the section forbids.

Do not create a larger fake registry only to make more suggestions appear.
Completion should reflect the same command registration/capabilities chosen by
the owning application. A provider update should refresh completion from a new
`registry.Snapshot()`.

## Screen Rule metadata

The bundled Screen Rule help is intentionally explicit:

- `sr_execute ruleName, commandName` takes the name of an existing Screen Rule
  and a command name defined by the host. It creates no script variables.
- `sr_result(ruleName, boxName, commandName)` asks that existing host Screen
  Rule for a string result associated with the host-defined rule/box/command
  names. The script receives the return value normally, for example:
  `local result = sr_result("Rule", "Box", "Command")`.

There are no implicit variables created by either command.

## Verification

Smoke executes every Core metadata example and every rich bundled-provider
example. The independent CoreConsumer also creates a catalog from a legacy
plugin descriptor and verifies that editor metadata lookup invokes no provider
callback. The full solution remains `netstandard2.0`-compatible for Core and
does not add a WPF/Windows dependency.


## Structured next-stage help fields

`CommandEditorMetadata` keeps its existing three-argument constructor and adds
an additive rich overload carrying:

- `Arguments`;
- `Returns`;
- `Errors`.

`EditorCompletionItem` additionally exposes those three strings plus the
immutable `Capabilities` list projected from the real `CommandDescriptor`.
Legacy provider descriptors remain valid and receive empty structured fields
plus the existing generic syntax/insert/example fallback.

Every command introduced by Coordination, Shared snapshot/wait and advanced
Storage ships nonempty structured Arguments/Returns/Errors metadata. The new
`type_of`/bit functions have the same information directly in the Core
catalog. Consumers must continue to use `LanguageEditorCatalog`; do not build
a second command/help database.
