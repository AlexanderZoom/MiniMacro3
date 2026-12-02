# RUN000002 architecture self-review (static only)

- Core Hosting owns immutable provider descriptors, snapshots, duplicate/version rules and leases.
- Core Semantics owns signature checks and static host export enumeration.
- Core Runtime owns cancellation, preflight, invocation fault translation, call stack and cleanup orchestration.
- Automation owns optional domain adapters; no dependency from Core to Automation.
- Independent consumer project references Core only. No plugin loader or GUI introduced.
- No production handwritten file exceeds 500/800 lines (static check).
- Known risk: no .NET compiler in environment; cannot claim Roslyn, runtime, format or tests PASS.
- Known risk: conservative capability preflight includes unreachable declarations; dynamic variable type flow is not yet proven.
- Known risk: host owns per-session resource cleanup, not a sandbox for untrusted DLLs.

Decision: substantial source progress, QUALITY_GATE=NOT_PASSED, DONE=0/76.
