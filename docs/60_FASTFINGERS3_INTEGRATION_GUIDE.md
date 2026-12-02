# FastFingers3 — MiniMacro2 editor metadata integration guide

This guide does **not** modify FastFingers3. It describes the integration point
for the owning application. It was checked against
`AlexanderZoom/FastFingers3` `main` at
`c04c4d9185d0bca1f837f907b7d3d4dfdd469902`.

## .NET Framework 4.8 host compatibility

MiniMacro2 product assemblies remain `netstandard2.0` with stable CLR
`AssemblyVersion=1.0.0.0`. The repository's separate Windows
`net48` consumer loads Core, Automation, Storage and Compatibility and
executes the extended language through the public API. Exact SHA
`a3bcace07f512b37c98f3fc983022c577a91cdf4` passed that gate in run
`45958253013`.

This keeps the framework-compatibility proof on the MiniMacro2 side.
FastFingers3 source does not need to be changed merely to demonstrate that
the libraries are consumable by a .NET Framework 4.8 host.

## Existing FF3 integration points

The observed FF3 code already compiles editor text with the real MiniMacro2
compiler in:

- `FastFingers/FastFingers/Classes/MacroEditorIntelligence.cs`;
- `MacroEditorIntelligence.Inspect` builds a `CommandRegistry` using
  `MacroThread.RegisterFastFingersMiniMacro2Automation` and
  `MacroThread.RegisterFastFingersMiniMacro2Commands`;
- `MacroEditorIntelligence.Complete` still uses a hard-coded
  `StatementCommands` string array;
- `FastFingers/FastFingers/Classes/MacroCompletionItem.cs` currently replaces
  the completion segment with the displayed `Text` only;
- runtime registration lives in
  `FastFingers/FastFingers/Classes/MacroThread.cs`.

The integration should preserve these FF3 policies and replace only the
duplicated editor-language list.

## 1. Build metadata from the same command surface

After FF3 has registered exactly the commands that its editor/runtime exposes:

```csharp
CommandCatalog snapshot = registry.Snapshot();
IReadOnlyList<EditorCompletionItem> language =
    LanguageEditorCatalog.Create(snapshot);
```

Do not register extra Automation/Storage/plugin commands merely to populate
completion. If a command is not present in the FF3 registry, it should not be
advertised as available.

The current FF3 Automation filter retains
`type`, `move`, `scroll`, `pixel`, `sr_execute` and `sr_result`.
Those descriptors now carry rich MiniMacro2 metadata automatically because
filtering `AutomationProvider.CreateDescriptors(host)` preserves each
descriptor's `EditorMetadata`.

## 2. Stop treating a command name as insertion text

FF3's current `MacroEditorSuggestion` has only `Text` and `Description`,
and `MacroCompletionItem.Complete` inserts `Text`.

The editor model should keep at least:

```csharp
Trigger
InsertText
Description
Syntax
Example
```

The AvalonEdit completion row may display `Trigger`, but completion must
replace the segment with `InsertText`. The description panel can show:

```text
<Description>
Syntax: <Syntax>
Example:
<Example>
```

This is the change that makes choosing `sr_result`, `dict_get`,
`regex_replace`, etc. insert a usable form instead of only the bare name.

## 3. Preserve FF3 context rules

`LanguageEditorCatalog` is context-neutral. FF3 should keep its existing
section restrictions:

- Main statement position: language statement items and registered provider
  actions;
- inside a procedure body: the same plus `return`;
- Procedures top level: keep FF3's `proc`-only policy;
- Defaults: keep the policy enforced by
  `ValidateFastFingersMiniMacro2Sections`; do not broaden it merely because
  the catalog contains other constructs;
- after `run`: keep using `MacroTextNavigation.Scan` for locally declared
  procedures;
- expression completion: use `BuiltinFunction` and `ProviderFunction`
  items when the caret is in an expression context.

The catalog is case-sensitive because MiniMacro2 identifiers/keywords are
case-sensitive.

## 4. FF3-owned commands and plugins

Commands registered by
`RegisterFastFingersMiniMacro2Commands` are FF3-owned descriptors
(`org.fastfingers.input`, `org.fastfingers.compat`, etc.). They will already
appear dynamically through the generic legacy fallback.

For exact FF3-specific syntax/examples, FF3 can enrich each descriptor without
changing MiniMacro2:

```csharp
descriptor.WithEditorMetadata(
    new CommandEditorMetadata(
        "mouseclick button",
        "mouseclick \"left\"",
        "mouseclick \"left\"\n"))
```

Third-party plugin commands work the same way. A newly loaded command appears
after FF3 rebuilds completion from the new `registry.Snapshot()`; no parser
change is required.

## 5. Screen Rule commands

The current bundled metadata removes the previous ambiguity:

- `sr_execute "RuleName", "CommandName"` — both strings are names from the
  existing Screen Rule configuration owned by FF3/host. The action does not
  create variables.
- `sr_result("RuleName", "BoxName", "CommandName")` — the three strings identify
  the host rule, result/box and command. It returns a **string**. To retain it:
  `local value = sr_result("RuleName", "BoxName", "CommandName")`.

FF3 should display this help verbatim or equivalently; it should not claim that
MiniMacro2 implicitly imports Screen Rule variables.

## 6. Refresh and safety

Metadata projection is callback-free. Showing a completion popup must never
call the provider action/function. Refresh from a new immutable snapshot after
catalog/plugin changes; do not mutate a snapshot in place.

Execution still uses FF3's existing compiler/runtime/capability/cleanup path.
Editor metadata does not grant capabilities, bypass preflight, alter
Pause/Resume, or change held-input cleanup.

## Acceptance for the FF3-side change

When FF3 consumes this guide, extend its existing
`MacroEditorIntelligenceRegression` / WPF workflow tests so they prove:

1. completion entries come from the actual MiniMacro2 registry;
2. selecting a rich item inserts `InsertText`, not only its trigger;
3. descriptions contain syntax and example;
4. `sr_execute` and `sr_result` show the host-name semantics above;
5. plugin commands appear after registration without editing the hard-coded
   command list;
6. existing Main/Proc/Defaults section restrictions and `run Proc`
   completion remain unchanged.

No FastFingers3 source was changed by the MiniMacro2 extension task.


## Next-stage metadata consumption

The next-stage MiniMacro2 catalog adds `Arguments`, `Returns`, `Errors`
and `Capabilities` to each `EditorCompletionItem`. FastFingers3 may display
these fields in F1/AI context directly from the same actual registry snapshot:

```text
Description
Syntax: ...
Arguments: ...
Returns: ...
Errors: ...
Capabilities: ...
Example:
...
```

This applies automatically to registered `MiniMacro2.Coordination`, Shared
snapshot/wait and advanced Storage commands. FF3 must not advertise a provider
that its runtime did not register. No FastFingers3 source is modified by this
MiniMacro2 task; consuming these fields is an FF3-side integration action.

New Core builtins (`type_of` and bit functions) appear through
`LanguageEditorCatalog.Core` without any hard-coded FF3 list.
