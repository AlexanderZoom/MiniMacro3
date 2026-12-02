# MiniMacro2 — native quality and evidence trust gate

The release candidate is **not** certified merely because a shell command contains
`PASS`. It must produce real .NET output on the exact checked-out commit. The
mandatory Linux CI executes restore, Release build, 1170+ positive and negative
Smoke tests, independent CoreConsumer, CLI, and only then the native quality
steps in `scripts/ci-native-quality.sh`.

Native quality requirements on all six projects:

1. `dotnet build` with `-warnaserror`, `EnableNETAnalyzers=true`, and
   `RunAnalyzersDuringBuild=true`, with zero compiler/analyzer warnings.
2. `dotnet format whitespace` on the **entire solution** with
   `--verify-no-changes --no-restore`, exit code zero.
3. `dotnet format analyzers` on the **entire solution** with
   `--verify-no-changes --no-restore`, exit code zero.
4. Independent source audit for prohibited warning suppression, stub logic,
   component boundaries and 800-line handwritten production limit.
5. Adversarial evidence validation: a different SHA, unexecuted native check,
   nonzero warning/failure/skipped count or absent core/CLI attestation must
   **never** be accepted as a fully passing quality report.

**Existing documented compiler exception:** Core presently uses `NoWarn=1591`
for incomplete **public XML documentation** on preexisting public surface.
This exception is limited to the missing XML documentation diagnostic `CS1591`;
it does not disable other compiler errors, analyzers, or runtime contract tests.
The project should ultimately document the public surface and remove this
exception. It must not be represented as complete XML documentation coverage.

The native format/analyzer results are `NOT_EXECUTED` outside environments with
an actual .NET SDK. A failed formatter is `FAIL`, not a pass silently changed
by invoking a mutating formatter or disabling a rule. Historical Windows/DPI
and real FastFingers adapter compatibility remain outside Linux validation.
