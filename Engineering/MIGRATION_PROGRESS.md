# MiniMacro3 migration progress

## Current state

Status: M1 ACCEPTED / MINIMACRO3 3.0.3 .NET 10 BASELINE FROZEN FOR FF4 INTEGRATION

Current boundaries:

- frozen legacy source: `AlexanderZoom/MiniMacro2@0c45eed25d8a2b7d605f6c97af42f478c5e4037d`, legacy package version `1.2.0`;
- accepted MiniMacro3 executable checkpoint: `7d839c630d77b13f4c27968d3bd019f7f838d8b2`;
- accepted product/package version: `3.0.3`, file version `3.0.3.0`;
- target: `net10.0` for the active Core generation, with the dedicated Windows compatibility projects remaining on their defined Windows targets;
- acceptance: `MM3-LOCAL-CI-006`, attempt 1, exact tested SHA `7d839c630d77b13f4c27968d3bd019f7f838d8b2`, validator `1.0.2`, **PASS**;
- source-of-truth recheck immediately before this documentation-only update: `main` was `7847d9dd12e4ce9ad058caab3dec54c955c7ba3c`;
- compare from the accepted executable SHA to that pre-update head: five commits, changing only `Engineering/LOCAL_VALIDATION/REQUESTS/MM3-LOCAL-CI-006.json` and `Engineering/MIGRATION_PROGRESS.md`; executable delta is zero. This recovery update itself is documentation-only.

Migration rule:

- MiniMacro semantics and accepted compatibility behavior remain frozen for FF4 integration.
- Do not change MM3 merely to clean up or modernize code.
- A further MM3 executable/package change requires a concrete FF4 migration blocker, a monotonic major-3 version increase above 3.0.3, and a new exact-SHA Local Validator PASS.
- Physical mixed-DPI owner evidence remains explicitly unverified; no such PASS is inferred from CI-006.

Next:

- keep MM3 frozen while FF4 F5 migration proceeds;
- use the exact accepted 3.0.3 snapshot as the FF4 dependency authority;
- reopen MM3 only if a demonstrated FF4 compatibility blocker cannot be solved without an MM3 change.

## Preparation note: Windows-safe baseline import

The MiniMacro3 bootstrap was hardened in commit `d51d6d90fc348d4fc5f0c0f4c0b6cbb0eb69c939`.

It now verifies/stages exact frozen MiniMacro2 Git blob SHA + file mode in the Git index rather than relying on re-hashed Windows working-tree bytes. This avoids false parity failures caused by line-ending materialization.

The owner VM log showed the full MiniMacro2 source set staged, but the commit initially failed only because Git author identity was not configured. The MiniMacro3 baseline is not accepted until the successful commit is pushed and GitHub state is verified.


## Accepted MiniMacro3 frozen baseline

Accepted MiniMacro3 baseline commit:

`5d838451bc2c74d93523717def4f0b7192a7f372`

Source:

`AlexanderZoom/MiniMacro2@0c45eed25d8a2b7d605f6c97af42f478c5e4037d`

Acceptance evidence:

- GitHub-side independent comparison covered all 481 frozen MiniMacro2 source blobs;
- all 481 legacy paths are present in MiniMacro3;
- blob SHA mismatches: 0;
- file-mode mismatches: 0;
- MiniMacro3 tree contains 487 blobs total;
- exactly 6 additional files are migration-control documents/scripts;
- owner VM reported clean working tree after push.

MiniMacro3 framework migration must use `5d838451bc2c74d93523717def4f0b7192a7f372` as its accepted imported legacy starting point, with later preparation-document commits allowed on top.


## Local Validator 1.0.1 startup fix

Windows restart acceptance exposed a validator-package configuration defect: both watchdog workers exited immediately because `watchdog_stale_seconds=5400` was not greater than the maximum check timeout (5400) plus the worker's mandatory 120-second safety margin. The watchdog hosts themselves remained alive and hit their hourly worker-start limit.

Corrected package: `FF4-MM3-LocalValidator-1.0.1.zip`.

Package SHA-256: `d153c8b39bda2bd5a3e9c365de047044582d5f262d84d34731eb3b8150e1b7c6`.

Changes are intentionally limited to validator infrastructure: both config templates now use `watchdog_stale_seconds=6000`, and `SmokeTest.ps1` rejects any future config violating the timeout margin. No FF4/MM3 product code is changed.

Windows runtime acceptance remains pending until both restarted watchdog stacks stay alive and LocalValidator processes are observed after applying the corrected config.

The same 1.0.1 package also changes only validator autostart arguments to include `-WindowStyle Hidden`, removing the visible watchdog consoles seen during restart acceptance.


## Local Validator 1.0.2 package retention and task status

Canonical validator package is now stored in the FastFingers4 repository:

`Engineering/LOCAL_VALIDATION/packages/FF4-MM3-LocalValidator-1.0.2.zip`

SHA-256:

`3ccc01e6e8089e8bf80edb00fd3108c517dce2312f696482c07c976aefc50ce7`

Repository storage verification compared the complete base64 representation of the GitHub binary blob against the locally built package: exact match.

The task/status implementation source is retained in the FastFingers4 master migration repository at:

`Engineering/LOCAL_VALIDATION/validator-src/1.0.2/LocalValidator.ps1`

Version 1.0.2 adds human-readable runtime status without changing FF4/MM3 product code:

- current state: `runtime/current-status.txt`;
- transition history: `runtime/status.log`;
- each line includes UTC, project, task id, attempt, status, check, exact SHA, and detail;
- states include IDLE, PREPARING, FETCHING, RUNNING, CHECK_PASS/FAIL/TIMEOUT/ERROR, PUBLISHING, and final PASS/FAIL/ERROR.

The validator remains installed as two independent instances (`C:\FF4Validator` and `C:\MM3Validator`). The package is stored only once in the FF4 master migration repository to avoid divergent duplicate package copies.

Windows runtime acceptance for validator 1.0.2 is still pending. Do not infer PASS from package creation or repository storage.


## Local Validator 1.0.2 Windows/E2E acceptance

Owner Windows VM acceptance completed on 2026-12-02.

Observed runtime startup:

- installed `C:\MM3Validator\LocalValidator.ps1` reports `$script:Version = '1.0.2'`;
- direct `-Init` created `runtime/current-status.txt`;
- MM3 reached `PROJECT=MM3 TASK=- ATTEMPT=0 STATUS=IDLE`;
- watchdog/Scheduled Task chain remained live after restart.

End-to-end request/result transport was then exercised through the normal GitHub flow:

- request: `MM3-LOCAL-CI-001`, attempt 1;
- requested executable SHA: `4197cd1e6bc93ffa3428ccec44d1d611aed2001a`;
- requested bundle: `mm3-ci-gate`;
- request commit: `a21bfa0e278066e1baf5406f1dd62eb31ce852c2`;
- validator version in saved result: `1.0.2`;
- saved result was successfully published to `mm3-validation-results`.

The saved result status is intentionally **FAIL**, not infrastructure failure:
`MM3Gate.ps1` rejected the still-frozen legacy `VersionPrefix 1.2.0`
because MiniMacro3 requires major version 3 before the migration gate may pass.
This confirms that request discovery, exact-SHA checkout, check execution,
failure capture, result publication and validator-version reporting all work
end to end.

Therefore Local Validator 1.0.2 Windows/E2E infrastructure acceptance is
**PASS**. No MiniMacro3 product-gate PASS is inferred from this checkpoint.

Two validator-update defects were discovered during installation and remain
separate follow-up infrastructure work:

- `InstallAutostart.ps1` is too strict when replacing a Scheduled Task created
  by an earlier validator version;
- replacing validator files does not by itself guarantee termination of the
  already-running old Host/Watchdog/Worker process tree.

These defects do not invalidate the accepted request/result execution path,
but future validator package upgrades must not rely on manual process cleanup.


## M1 .NET 10 migration candidate

Candidate commit:

`4e4e30753dbcae6a622163286e6c21321c4e83d3`

This checkpoint starts from the accepted frozen MiniMacro3 baseline and changes only migration-required executable/build inputs:

- package/product version: `3.0.0`; file version: `3.0.0.0`;
- `global.json`: .NET 10 SDK generation (`10.0.100`, `latestFeature` roll-forward);
- active runtime projects: `netstandard2.0` -> `net10.0`;
- active executable tests/tools: .NET 8 -> `net10.0`, with Windows legacy interop on `net10.0-windows`;
- CI SDK setup: .NET 8 -> .NET 10;
- the .NET Framework 4.8 consumer fixture remains preserved as historical reference evidence and no longer constrains the active MiniMacro3 runtime target.

No MiniMacro language semantics, public commands/signatures, namespaces, assembly names, runtime source logic, or legacy fixture source were changed.

Acceptance is pending a saved local-validator result for the exact candidate SHA. Commit creation and request creation are not PASS.


## M1 validator-harness compatibility correction

GitHub CI on candidate `4e4e30753dbcae6a622163286e6c21321c4e83d3` exposed a pre-existing harness inventory defect before restore/build:

- `tools/check_quality_gate.py` enumerated the repository SDK projects but omitted the already-existing baseline project `MiniMacro2.DiagnosticSmoke`;
- the quality policy therefore failed with `Missing or extra SDK project: ['MiniMacro2.DiagnosticSmoke']`;
- no runtime source or MiniMacro semantics were implicated;
- Windows .NET 10 native DPI ABI and legacy interop workflows both completed successfully on the same candidate SHA.

Harness-only correction commit:

`bdb5e1daa9b18758f8d4ff3d6258e710797e8d07`

The correction only adds `MiniMacro2.DiagnosticSmoke` to the expected project inventory. MiniMacro3 executable inputs and version remain unchanged at `3.0.0`.

GitHub Actions evidence is diagnostic only; acceptance still requires the saved local-validator result for an exact SHA.


## M1 migration checkpoint 3.0.1

The local validator rejected the harness-correction checkpoint because migration policy treats `tools/check_quality_gate.py` as an executable checkpoint input. This is expected enforcement, not a product regression.

The subsequent smoke run also demonstrated that `VersionMetadataTests` still expected the legacy package version `1.2.0`; only that generation-version expectation was updated while stable compatibility assertions remain unchanged:

- AssemblyVersion remains `1.0.0.0`;
- language engine routing remains `"2"`;
- existing provider protocol versions remain unchanged.

Monotonic version checkpoint:

`1130cd3d65040e0c77b58045bd19c678af111942`

Version:

- `VersionPrefix = 3.0.1`
- `PackageVersion = 3.0.1`
- `FileVersion = 3.0.1.0`

No runtime source logic or MiniMacro semantics changed in this checkpoint.

Acceptance requires a saved Local Validator result for this exact SHA.


## Accepted MiniMacro3 .NET 10 baseline

Accepted executable checkpoint:

`1130cd3d65040e0c77b58045bd19c678af111942`

Version:

`3.0.1` / file version `3.0.1.0`

Acceptance evidence:

- Local Validator request: `MM3-LOCAL-CI-004`, attempt 1;
- saved result: `validation/results/MM3-LOCAL-CI-004-1-1130cd3d65040e0c77b58045bd19c678af111942.json`;
- validator: `1.0.2`;
- result: `PASS`;
- .NET SDK observed by validator: `10.0.404`;
- Core target: `net10.0`;
- version progression: `3.0.0 -> 3.0.1`;
- restore/build: PASS, 0 warnings, 0 errors;
- Smoke: `1479 passed, 0 failed`;
- independent CoreConsumer: PASS;
- public CLI integration and negative gates: PASS;
- native quality gates: PASS;
- Windows legacy interop acceptance: PASS;
- Windows native DPI ABI acceptance: PASS.

The validator explicitly did not claim physical mixed-DPI owner evidence; that physical acceptance remains unverified and is not required to freeze this headless/runtime migration baseline.

No production runtime C# source was changed by the .NET 10 migration checkpoint. The accepted diff from the pre-migration preparation head is limited to target frameworks, SDK/version/build wiring, migration harness compatibility, and the package-version test expectation.

This exact SHA is now the frozen MiniMacro3 baseline to integrate into FastFingers4. Further MM3 changes require a new executable checkpoint, version increment where applicable, and a new exact-SHA Local Validator PASS.

## F3 FF4 next-stage builtin compatibility checkpoint 3.0.2

FastFingers4 F2 host-runtime validation reached the first bundled-plugin
migration blocker after all earlier host/editor regressions through
MacroEditorIntelligence passed. The controlling FF4 specification requires F3
MiniMacro3 integration before F4 plugin migration.

A direct parity audit established a genuine F3 surface incompatibility between
the frozen FF4 embedded MiniMacro2 snapshot and the accepted standalone MM3
baseline: standalone MM3 exposes seven next-stage fallback built-ins which the
embedded FF4 engine did not expose:

- `type_of`;
- `bit_and`;
- `bit_or`;
- `bit_xor`;
- `bit_not`;
- `bit_shift_left`;
- `bit_shift_right`.

The broader `IsExtensionBuiltin` set must not be disabled because FF4 already
used the older extension functions such as math/string/regex/time helpers.

Executable compatibility checkpoint:

`3bef096ef84e87a883a00bd9ebed81e853818a0d`

Version:

- `VersionPrefix = 3.0.2`;
- `PackageVersion = 3.0.2`;
- `FileVersion = 3.0.2.0`;
- stable `AssemblyVersion = 1.0.0.0` remains unchanged.

The change is deliberately opt-in and compile-time only:

- `new MacroCompiler()` preserves the accepted MM3 behavior and continues to
  admit all next-stage built-ins;
- `new MacroCompiler(allowNextStageBuiltins: false)` suppresses only the
  seven standalone next-stage fallback built-ins during semantic admission;
- older extension built-ins remain admitted;
- a provider function with the same name (for example provider-owned
  `type_of`) still has catalog precedence and remains valid;
- runtime builtin implementation is unchanged.

Targeted smoke coverage verifies that compatibility mode:

- reports `MM2-E-UNKNOWN-FUNCTION` for the seven next-stage names in
  expression position;
- preserves legacy unknown-action and unknown-macro classification for
  `type_of` used as an action or `run` target;
- keeps the pre-existing `floor()` extension builtin available;
- keeps provider-owned `type_of` compilable and dispatches to the provider.

Existing default next-stage tests remain unchanged and continue to protect the
accepted standalone behavior, including execution, edge semantics, provider
shadowing and editor metadata.

This is a narrowly scoped F3 migration compatibility API. It does not change
the default MiniMacro language, runtime dispatch, provider contracts or
existing command signatures.

Acceptance requires a saved Local Validator result for exact SHA
`3bef096ef84e87a883a00bd9ebed81e853818a0d`. Commit creation and GitHub
workflow status are not PASS.

## Accepted FF4 compatibility baseline 3.0.2

Accepted executable checkpoint:

`3bef096ef84e87a883a00bd9ebed81e853818a0d`

Version:

`3.0.2` / file version `3.0.2.0`

Acceptance evidence:

- Local Validator request: `MM3-LOCAL-CI-005`, attempt 1;
- saved result:
  `validation/results/MM3-LOCAL-CI-005-1-3bef096ef84e87a883a00bd9ebed81e853818a0d.json`;
- validator: `1.0.2`;
- result: **PASS**;
- .NET SDK: `10.0.404`;
- Core target: `net10.0`;
- version progression: `3.0.1 -> 3.0.2`;
- full solution build: 0 warnings, 0 errors;
- Smoke: `1480 passed, 0 failed`;
- independent CoreConsumer: PASS;
- public CLI positive/negative integration gates: PASS;
- native quality gates: PASS;
- Windows legacy interop acceptance: PASS;
- Windows native DPI ABI acceptance: PASS.

The result explicitly reports
`HOST03_PHYSICAL_MIXED_DPI_NOT_VERIFIED`; no physical mixed-DPI owner PASS is
inferred.

The new smoke count includes the FF4 compatibility-mode assertion. Default
`new MacroCompiler()` next-stage behavior remains accepted; the opt-in
`allowNextStageBuiltins: false` path hides only the seven standalone
next-stage fallback built-ins while preserving older extension built-ins and
provider shadowing.

This exact SHA is the accepted MiniMacro3 baseline for the FastFingers4 F3
integration. Further MM3 executable changes require another version increment
and exact-SHA Local Validator acceptance.

## MM3-LOCAL-CI-005 acceptance and remaining FF4 diagnostic-parity blocker

Saved Local Validator result:

- request: `MM3-LOCAL-CI-005`, attempt 1;
- tested executable SHA:
  `3bef096ef84e87a883a00bd9ebed81e853818a0d`;
- validator: `1.0.2`;
- result: **PASS**;
- version progression: `3.0.1 -> 3.0.2`;
- SDK: `10.0.404`;
- Core target: `net10.0`;
- restore/build: PASS, 0 warnings, 0 errors;
- Smoke: `1480 passed, 0 failed`;
- CoreConsumer, public CLI, native quality, Windows legacy interop and Windows
  native DPI ABI gates: PASS;
- physical mixed-DPI owner evidence remains explicitly unverified.

The opt-in `MacroCompiler(allowNextStageBuiltins: false)` boundary is therefore
accepted for the behavior it currently tests, while default MM3 behavior remains
unchanged.

A subsequent direct parity audit found one remaining diagnostic mismatch before
FF4 may consume this mode. `SemanticChecker` disables the seven next-stage
fallback built-ins, but its `ExpressionTypeInference` still recognizes their
MM3 return kinds. The frozen FF4 embedded engine does not.

Concrete consequence: in compatibility mode an expression such as
`type_of(1) - 1` can report both `MM2-E-UNKNOWN-FUNCTION` and an additional
`MM2-E-BINARY-TYPE` because `type_of` is still inferred as String. The
frozen embedded engine treats the unknown function as unknown-typed and does not
emit that secondary type diagnostic. Number-returning next-stage names can
similarly create secondary boolean/type diagnostics.

This is a demonstrated F3 diagnostic-parity blocker. The next MM3 executable
checkpoint must make `ExpressionTypeInference` honor the same
`allowNextStageBuiltins` policy while preserving provider-function type
precedence and all default MM3 behavior. It requires a new major-3 version and
exact-SHA Local Validator acceptance before FF4 integration continues.

## F3 FF4 diagnostic-parity compatibility checkpoint 3.0.3

Executable checkpoint:

`7d839c630d77b13f4c27968d3bd019f7f838d8b2`

Version:

- `VersionPrefix = 3.0.3`;
- `PackageVersion = 3.0.3`;
- `FileVersion = 3.0.3.0`;
- stable `AssemblyVersion = 1.0.0.0` remains unchanged.

Blocker resolved:

The accepted 3.0.2 FF4 compatibility compiler suppressed semantic admission of
the seven standalone next-stage fallback built-ins, but
`ExpressionTypeInference` still assigned their standalone MM3 return types.
That could add secondary static-type diagnostics which the frozen FF4 embedded
engine never emitted for an unknown function.

The 3.0.3 change is limited to that diagnostic-parity boundary:

- `SemanticChecker` passes the existing `allowNextStageBuiltins` policy to
  `ExpressionTypeInference`;
- `ExpressionTypeInference` preserves its existing default constructor
  behavior and receives an internal compatibility-aware overload;
- provider function type metadata still has precedence over fallback built-ins;
- only after provider lookup, compatibility mode treats the same seven
  next-stage fallback names as unknown-typed;
- the exact seven-name predicate is shared with `SemanticChecker` rather than
  duplicated;
- runtime builtin implementations, command registry, providers, editor
  metadata and default `new MacroCompiler()` behavior are unchanged.

Targeted smoke additions prove diagnostic parity for both return-kind classes:

- `type_of(1) - 1` retains `MM2-E-UNKNOWN-FUNCTION` without leaking the
  standalone String type into an extra `MM2-E-BINARY-TYPE`;
- `if bit_and(1, 1) { ... }` retains `MM2-E-UNKNOWN-FUNCTION` without
  leaking the standalone Number type into an extra
  `MM2-E-CONDITION-TYPE`.

The previously accepted 3.0.2 default next-stage behavior and provider-shadow
coverage remain unchanged.

Acceptance is pending an exact-SHA Local Validator result for
`7d839c630d77b13f4c27968d3bd019f7f838d8b2`. No PASS is inferred from the
commit itself or from GitHub Actions.

## Accepted FF4 diagnostic-parity baseline 3.0.3

Accepted executable checkpoint:

`7d839c630d77b13f4c27968d3bd019f7f838d8b2`

Version:

`3.0.3` / file version `3.0.3.0`.

Acceptance evidence:

- Local Validator request: `MM3-LOCAL-CI-006`, attempt 1;
- saved result:
  `validation/results/MM3-LOCAL-CI-006-1-7d839c630d77b13f4c27968d3bd019f7f838d8b2.json`;
- validator: `1.0.2`;
- result: **PASS**;
- SDK: `10.0.404`;
- Core target: `net10.0`;
- version progression: `3.0.2 -> 3.0.3`;
- restore/build: PASS, 0 warnings, 0 errors;
- full MM3 CI gate: PASS;
- Windows legacy interop and Windows native DPI ABI acceptance: PASS.

The result explicitly retains
`HOST03_PHYSICAL_MIXED_DPI_NOT_VERIFIED`; no physical mixed-DPI owner PASS is
inferred.

The 3.0.3 checkpoint preserves default standalone MM3 behavior and closes the
remaining FF4 compatibility-mode diagnostic cascade: disabled next-stage
fallback built-ins no longer leak their standalone return types into secondary
static type diagnostics, while provider function type precedence remains
unchanged.

This exact SHA is now the frozen MiniMacro3 baseline for FastFingers4 F3.
Further MM3 executable changes require a newly proven migration blocker, a new
major-3 version and a new exact-SHA Local Validator PASS.



## Emergency recovery source-of-truth recheck — 2026-12-03 10:08 UTC

GitHub was re-read before any further MiniMacro3 executable change.

- pre-update MM3 main: `7847d9dd12e4ce9ad058caab3dec54c955c7ba3c`;
- accepted executable remains `7d839c630d77b13f4c27968d3bd019f7f838d8b2`, version `3.0.3` / file version `3.0.3.0`;
- compare from accepted executable to pre-update main: five commits, only `Engineering/LOCAL_VALIDATION/REQUESTS/MM3-LOCAL-CI-006.json` and `Engineering/MIGRATION_PROGRESS.md`; executable delta zero;
- result branch remains `061d0bea4ade7b97fab97642bfea63c28f840b93`, `MM3-LOCAL-CI-006 attempt 1`;
- saved exact-SHA result remains PASS for `7d839c630d77b13f4c27968d3bd019f7f838d8b2` with validator 1.0.2;
- MM3 therefore remains frozen for FF4 F5 work. No new MM3 executable/version checkpoint is justified by current evidence.
