# MiniMacro2 — offline verification of owner native/HOST-03 evidence

**RUN000113 / independent library, no FastFingers coupling.** This is a
fail-closed *evidence consistency checker* for `OPS-08`, not an acceptance
shortcut. It runs on Python 3 (stdlib only) without installing .NET, accessing
GitHub, executing untrusted ZIP contents, or emitting real input events.

## Invocation

```bash
python3 tools/verify_owner_evidence.py \
  --sha <exact-40-character-published-GitHub-commit> \
  --tree <exact-40-character-Git-tree> \
  --native NATIVE_EVIDENCE_YYYYMMDD_HHMMSS.zip \
  --host03 HOST03_EVIDENCE_YYYYMMDD_HHMMSS.zip --require-watch \
  --source-zip SOURCE_MiniMacro2_<commit>.zip
```

The optional `--source-zip` independently hashes the actual source ZIP bytes
and requires SHA256 agreement with **every supplied evidence archive**. Without
it, a provenance hash is only a self-reported claim (`source_zip_bytes` is
`NOT_EXECUTED`). When both native and HOST-03 evidence are supplied, even
without the source ZIP their claimed source hashes must agree; mismatch,
missing or duplicated source hashes are rejected. An actual source hash match
establishes byte identity, **not** by itself that those bytes match an
independently authenticated Git tree. Keep the exact Git blob/tree audit as a
separate gate.

Either evidence ZIP may be omitted to review evidence incrementally; the missing side
is `NOT_EXECUTED`. `--require-watch` causes a missing physical scale-drift test
to be a hard error. The command prints JSON and exits `0` only if **every
supplied artifact** passes the applicable checks; it exits `2` for invalid,
partial or inconsistent supplied evidence. A zero exit **never** means that
76/76 requirements passed, that GitHub CI passed, or that automatic scheduler
shutdown is authorized. Those are separately reviewed and recorded gates.

Native evidence must have exact SHA/tree provenance, the eight native stages
(restore, Release build, Smoke, CoreConsumer, positive/negative CLI,
whitespace/analyzer formatting), logged stdout/stderr and actual successful
exit records. The expected negative CLI return code is **1** with
`MM2-E-UNKNOWN-COMMAND`; it is **not** a failed test. Smoke `PASS` lines must
match the `RESULT: N passed, 0 failed` summary. Build output must report zero
errors and warnings; CoreConsumer/CLI must include their completion markers.

HOST-03 evidence requires its own SHA/tree provenance, successful build and
`probe` exit, physical **two-or-more-monitor mixed-DPI** measurements and the native
cursor/script/mocked callback safety markers emitted by the pinned
`MiniMacro2.DpiAcceptance`. The optional `watch` stage is checked separately,
and a `probe` alone can never be presented as physical DPI-drift acceptance.
The verifier enforces the actual monitor count, one rectangular measurement
per distinct monitor/device with positive dimensions and physically plausible
DPI, and the per-monitor-aware Win32 acquisition marker for both stages.
Successful marker lines must occur **once** at line start, not in a warning
or as a substring of an unrelated message.
The owner must manually change scale for watch; the tool does not change it.

ZIP input is **never extracted**. Member filenames must be flat and unique;
member/total decompressed size is bounded, and traversal, encrypted or
unsupported compressed entries are rejected. Windows UTF-8 BOM, UTF-16LE and CRLF are supported; ancillary
Windows PowerShell 5.1 CP1251 WMI diagnostics are decoded without weakening
ASCII provenance or exit-record validation. Self-tests include forged SHA/tree, missing logs, false overall
success, Smoke count mismatch, wrong negative exit, fake mixed DPI, missing
physical markers, absent watch, duplicate or mismatched per-monitor records,
cross-archive source hash conflicts, source byte mismatches, repeated markers,
path traversal, duplicate entries, oversize members and Windows encoding:

```bash
python3 tools/test_verify_owner_evidence.py
```

The checker cannot cryptographically authenticate the owner, certify that
native callbacks actually released physical buttons/keys, verify the original
source ZIP bytes without independently supplied source, or query GitHub Actions
Billing and exact-SHA job status. These limitations are explicit and **may not**
be converted into PASS. Pair this evidence with GitHub commit/tree, actual
compiler/test logs, physical monitor screenshots and required final CI evidence
before changing `HOST-03`, `OPS-08` or `PROJECT_COMPLETE`.
