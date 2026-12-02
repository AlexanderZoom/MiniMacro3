# Local validation for FF4 / MiniMacro3

Validator package prepared from the proven FF3 local-validator design:

- package: `FF4-MM3-LocalValidator-1.0.1.zip`
- package SHA-256: `a78b48e9965fcba719b29e1488647f1e3e964d248b65a00e9dcb19bacc850cc0`
- core version: `1.0.1`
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

The package has passed static package/hash/JSON checks in the preparation environment. A real Windows `SmokeTest.ps1` and first repository initialization are still pending and must not be inferred.


Validator 1.0.1 fixes the startup configuration invariant: `watchdog_stale_seconds` is 6000 seconds, which is greater than the 5400-second maximum check timeout plus the required 120-second safety margin. SmokeTest now verifies this invariant.
