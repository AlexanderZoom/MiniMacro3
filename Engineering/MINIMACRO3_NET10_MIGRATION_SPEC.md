# MiniMacro3 .NET 10 migration specification

This repository is the new-generation successor to MiniMacro2.

Frozen legacy source:
`AlexanderZoom/MiniMacro2@0c45eed25d8a2b7d605f6c97af42f478c5e4037d`

Legacy package version:
`1.2.0`

New generation starts at:
`3.0.0` / file version `3.0.0.0`

## Absolute rule

This is a runtime-platform migration, not a rewrite.

Do not add language features.
Do not optimize the parser/runtime.
Do not redesign CommandRegistry.
Do not change command semantics.
Do not clean up unrelated code.
Do not rename namespaces/assemblies unless an actual generation-identity conflict requires it.
Do not preserve .NET Framework support in MiniMacro3 merely for FF3; frozen FF3 remains paired with MiniMacro2.

## Migration order

1. Import exact frozen MiniMacro2 working tree.
2. Verify byte parity.
3. Establish MiniMacro3 versioning.
4. Audit all projects and tests.
5. Move active runtime projects from `netstandard2.0` to `net10.0`, using `net10.0-windows` only where Windows APIs genuinely require it.
6. Preserve legacy fixtures as evidence where useful; do not force the new runtime to support net48.
7. Resolve only compiler/API/package compatibility blockers.
8. Run existing smoke/consumer/Windows tests with unchanged behavioral expectations.
9. Adapt validator namespace to `MM3-LOCAL-CI-XXX`.
10. Enforce monotonic product/package version progression.
11. Accept exact SHA only after saved validator PASS.
12. Freeze the accepted MiniMacro3 baseline for FF4 integration.

## Behavior that must remain stable

- lexical rules;
- parser behavior;
- semantic diagnostics;
- runtime evaluation;
- built-in functions;
- cancellation;
- timing;
- storage;
- provider lifecycle;
- CommandRegistry transactions;
- provider removal/replacement;
- session drain;
- shared data;
- automation contracts used by FastFingers;
- diagnostic locations/messages where tests depend on them.

Every difference must be classified as either a required modern-.NET compatibility change or a regression.

See the master specification in FastFingers4:
`Engineering/FF4_MM3_NET10_MIGRATION_SPEC.md`.
