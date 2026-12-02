# MiniMacro3 migration progress

Status: PREPARATION / BASELINE IMPORT NOT YET COMPLETE

Frozen source:
`AlexanderZoom/MiniMacro2@0c45eed25d8a2b7d605f6c97af42f478c5e4037d`

Frozen legacy package version:
`1.2.0`

Target:
- MiniMacro3 generation;
- .NET 10;
- starting version `3.0.0`;
- no language-semantic changes.

Completed:
- new repository initialized;
- frozen MiniMacro2 SHA identified;
- migration-only rules written;
- version progression requirement defined;
- validator adaptation requirement defined.

Not yet complete:
- full byte-for-byte baseline import;
- imported-file parity verification;
- validator adaptation;
- first MM3 baseline validation;
- target-framework migration.

Next:
1. import exact MiniMacro2 baseline;
2. verify parity;
3. receive/adapt validator;
4. create first MM3 validation request;
5. begin target-framework migration only after baseline is controlled.
