# Canonical MiniMacro2 concurrent RUN000082 reconciliation

Two independent hourly executions restored the same verified RUN000081
(`4da708721b9e0eeac23cbb9124ef3c05ab5cb4b7`) and produced separate
substantive commits before learning about the other's result:

- Library-first canonical RUN000082: `cfc8cfae9c290770f05628f6d66e37fcda2da907`
  (`MM2-RUN000082`), physical host callback drain cancellation, aborted
  maintenance rearming and FIFO fairness, plus executable regressions.
- Concurrent unpublished sibling: `598998368cbdd42bca7c62f32489eef464f7028b`
  (`MM2-RUN000082-ALT`), bounded host capability snapshots, coherent
  multi-capability authorization and runtime revocation, plus regressions.

The canonical RUN000082 Git bundle and ZIP were materialized from Library and
both SHA-256 values verified against its published manifest. Neither prior
artifact nor historical tag was overwritten. The sibling's original Git
commit and objects are retained. RUN000083 is a **two-parent Git merge**
whose ancestry must contain both SHA values. No force-push, rebasing, squashing,
rewritten timestamps or new independent project branch is permitted.

The merge adds cross-component E2E tests for a macro queued on a real
`MacroExtEventHost` admission gate while a screen capability is revoked or
made ambiguous. A queued macro must not invoke an unavailable or ambiguous
handler after its physical lease becomes available; a later independently
admitted macro may execute again when capability is restored.

Status of executable checks is `NOT_EXECUTED` until a .NET SDK is actually
available and all Smoke, CoreConsumer and CLI gates pass. Static/Git/Library
readback PASS alone never increments the 76 acceptance DONE count. Use the
verified RUN000083 bundle as the next bootstrap root, while preserving both
RUN000082 parents and their evidence as separate immutable history.
