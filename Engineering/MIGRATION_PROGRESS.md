# MiniMacro3 migration progress

Status: PREPARATION / MM3 BASELINE IMPORT ACCEPTED / VALIDATOR WINDOWS ACCEPTANCE PENDING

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
- owner-supplied FF3 validator 0.4.7 adapted into FF4/MM3 Local Validator 1.0.0.
- validator package SHA-256: `888c91d5f37bb3ae7710861e5188b92dd445695b109459bdc80afc8f069f28a1`.
- MM3 gate 1.0.1 prepared with existing behavioral CI reuse and history-based version enforcement.
- baseline bootstrap now verifies exact source Git blob SHA and file mode.

Not yet complete:
- full byte-for-byte baseline import;
- imported-file parity verification;
- Windows SmokeTest / validator initialization;
- first MM3 baseline validation;
- target-framework migration.

Next:
1. import exact MiniMacro2 baseline into MiniMacro3 and verify byte/mode parity;
2. in parallel with repository preparation, import the frozen FF3 baseline into the separate FastFingers4 repository so both new-generation starting points are fixed before migration;
3. commit both baseline imports before any framework-migration edit;
4. install MM3/FF4 validator instances on the Windows VM, run SmokeTest, and initialize result branches;
5. establish MiniMacro3 version 3.0.0 and create the first exact-SHA MM3 validation request;
6. begin MiniMacro3 target-framework migration first; FF4 code migration waits for accepted MM3 modern-.NET baseline.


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
