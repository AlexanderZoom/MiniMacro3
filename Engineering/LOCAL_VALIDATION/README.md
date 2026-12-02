# Local validation for FF4 / MiniMacro3

Current validator infrastructure version: **1.0.2**.

Canonical package is stored once in the FastFingers4 master migration repository:

- repository: `AlexanderZoom/FastFingers4`
- package: `Engineering/LOCAL_VALIDATION/packages/FF4-MM3-LocalValidator-1.0.2.zip`
- package SHA-256: `3ccc01e6e8089e8bf80edb00fd3108c517dce2312f696482c07c976aefc50ce7`
- source snapshot for task/status handling: `AlexanderZoom/FastFingers4/Engineering/LOCAL_VALIDATION/validator-src/1.0.2/LocalValidator.ps1`
- FF4 gate: `2.0.1`
- MM3 gate: `1.0.1`
- remote validator self-update: disabled initially

Install the same package as two independent instances:

- `C:\FF4Validator` with `config.ff4.json -> config.json`
- `C:\MM3Validator` with `config.mm3.json -> config.json`

Result branches:

- FF4: `ff4-validation-results`
- MM3: `mm3-validation-results`

Request prefixes:

- `FF4-LOCAL-CI-`
- `MM3-LOCAL-CI-`

Do not create a request until the requested commit exists on the corresponding `main`.

A request is not PASS. PASS exists only when the validator stores a result JSON for the exact requested SHA.

## Runtime task/status visibility

Validator 1.0.2 writes a single current-state line to:

- FF4: `C:\FF4Validator\runtime\current-status.txt`
- MM3: `C:\MM3Validator\runtime\current-status.txt`

It also appends every transition to:

- FF4: `C:\FF4Validator\runtime\status.log`
- MM3: `C:\MM3Validator\runtime\status.log`

Line format:

`UTC=<time> PROJECT=<FF4|MM3> TASK=<task-id> ATTEMPT=<n> STATUS=<state> CHECK=<check> SHA=<commit> DETAIL=<text>`

Example:

`UTC=2026-12-02T10:15:00Z PROJECT=MM3 TASK=MM3-LOCAL-CI-001 ATTEMPT=1 STATUS=RUNNING CHECK=mm3-headless SHA=<40hex> DETAIL=check started`

States used by the validator:

- `IDLE`
- `PREPARING`
- `FETCHING`
- `RUNNING`
- `CHECK_PASS`
- `CHECK_FAIL`
- `CHECK_TIMEOUT`
- `CHECK_ERROR`
- `PUBLISHING`
- final `PASS`, `FAIL`, or `ERROR`

Useful PowerShell commands:

```powershell
Get-Content C:\MM3Validator\runtime\current-status.txt
Get-Content C:\MM3Validator\runtime\status.log -Tail 30 -Wait
Get-Content C:\FF4Validator\runtime\status.log -Tail 30 -Wait
```

The watchdog may run hidden; these files are the supported human-readable status surface.

## Startup fixes retained from 1.0.1

- `watchdog_stale_seconds=6000`, greater than the 5400-second maximum check timeout plus the mandatory 120-second safety margin;
- `SmokeTest.ps1` checks this invariant;
- Scheduled Task watchdog startup uses `-WindowStyle Hidden`.

Package 1.0.2 has passed package/static/hash checks and Windows VM runtime/E2E acceptance. The normal request -> exact-SHA check -> result-publication path was exercised for both FF4 and MM3. The first product-gate requests correctly returned FAIL on the still-frozen legacy major versions (FF4 3.0.0.222; MM3 1.2.0); those failures confirm version enforcement and do not represent validator infrastructure failure.
