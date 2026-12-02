# MiniMacro2 — executable documentation and example acceptance (RUN000096)

## Quickstart: independently runnable v2 script

A user with .NET 8 SDK and this repository can run the self-contained Core-only
example using **one command** from the repository root:

```sh
dotnet run --project tools/MiniMacro2.Cli/MiniMacro2.Cli.csproj -c Release -- examples/hello.mm2
```

Expected application `log` lines: `Count: 1`, `Count: 2`, `Count: 3`, followed
by `Completed:` and a generated `RunId`. Its 3 waits are each `50ms` and the
CLI does **not** issue keyboard or mouse events. `examples/hello.mm2` only
needs `MiniMacro2.Core`; `ConsoleHost` handles logging and cancellable delays.

For full headless checks of six .NET projects, positive/negative Smoke,
independent CoreConsumer, CLI examples and documentation synchronization:

```sh
bash scripts/ci-dotnet.sh
```

This CI command uses no Windows desktop and opens no dialogs. It is not a
promise that a consumer application granted particular capabilities.

## Executable fixture manifest

| Committed source | Execution environment | Expected observable behavior |
| --- | --- | --- |
| `examples/hello.mm2` | Public CLI and Core-only mock | `LOG:Count: 1/2/3` in order |
| `examples/plugin.mm2` | Core + explicitly registered synthetic plugin | `BEEP:ok`, `LOG:External plugin predicate is ready` |
| `examples/cookbook.mm2` | Automation + mock `RecordingHost` | key/mouse/Screen Rule callback order and pixel, OCR, window results |
| `examples/negative/unknown_command.mm2` | Core-only compile + CLI | `MM2-E-UNKNOWN-COMMAND`, no `NEVER-RUN` |
| `examples/negative/invalid_type.mm2` | Core-only compile + CLI | `MM2-E-BINARY-TYPE`, no `NEVER-RUN` |
| `examples/negative/invalid_syntax.mm2` | Core-only compile + CLI | `MM2-E-PARSE`, no `NEVER-RUN` |

The plugin example intentionally **cannot run in the standalone CLI**, because
its commands are not supplied by Core. A host must first register
`beep` and `audio_ready` descriptors, or compilation must fail. The checked
independent CoreConsumer demonstrates public provider registration without
linking Automation, FastFingers or a loader.

The cookbook uses host contracts only: `window_active`, `rule`, `ocr`,
`pixel`, `sr_execute`, `key`, `move`, `click`. The included recording host
provides deterministic values; the test does not observe the user's screen,
perform OCR on a real window, or generate physical input. Coordinates are
**physical pixels** supplied by the host; Windows DPI conversion is not proven.

## Compiler and runtime error guide

See `docs/DIAGNOSTIC_REFERENCE.md` for the full literal `MM2-E-*` source code
index, the meanings of compiler/runtime failures, and their data boundaries.
On a compilation failure no script callback may execute, including earlier
`log` statements. The CLI returns 1 for ordinary syntax/semantic errors and
2 for source encoding or resource failures; a legacy `.xml` file is refused
with `MM2-E-LEGACY-ROUTE` (not sent through the v2 parser).

`python3 tools/check_documentation.py` detects missing literal diagnostic
codes and table explanations, checks that grammar keywords appear in the
language reference, and verifies every `.mm2` example has an approved
fixture declaration. Smoke executes those fixtures; the CLI gate asserts
both exit status and output for positive and negative examples. This is
source/example **synchronization**, not a proof that a real FastFingers DLL,
real monitor, or Windows GUI runs correctly.

## Public API and plugin boundaries

Use `CommandRegistry`, `CommandDescriptor`, `MacroCompiler`,
`MacroRuntime`, `IExecutionHost` and immutable catalog snapshots as in
`docs/IMPLEMENTATION_GUIDE.md`. The executable CoreConsumer is the
compilable API sample, including an independent provider that exports its
own action and predicate and checks missing-provider diagnostics, capability
preflight and catalog upgrade rollbacks.

The host retains installation, permission and unload ownership; Core has
neither a GUI nor any third-party plugin loader. `MiniMacro2.Automation` and
`MiniMacro2.Compatibility` are separate optional assemblies. The latter
routes unversioned XML to the host's **legacy** engine, not a translation
through the new syntax parser. See `docs/49_LEGACY_ENGINE_ROUTING_AND_MIGRATION_GATES.md`.

## Verification evidence and limits

Acceptance evidence is indexed by the immutable RUN ledger in Library, not by
an outdated statement in a historical README section. `DOC-01`/`03`/`04`/`05`/
`06` require the actual .NET CI and document audit on the published SHA.
`DOC-02` also requires independently verified language coverage of every
grammar form; keyword presence alone does **not** prove that exhaustive gate.
`OPS-01` requires the mandatory quality checks to have actually executed;
`OPS-07` requires an independent overall quality review beyond static limits.
