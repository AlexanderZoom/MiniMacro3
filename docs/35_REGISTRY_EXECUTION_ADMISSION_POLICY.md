# Registry-owned execution admission and FIFO invariants

**Engineering implementation (RUN000081 candidate).** The Core library owns
session admission independently from any Automation or FastFingers host. A
successful source audit is **not** evidence that the native .NET test suite
passed; Build, Smoke, CoreConsumer and CLI require actual execution.

## Separate responsibilities

`CommandRegistry` owns provider catalog revisions, maintenance/quarantine and
terminal shutdown. `RegistrySessionTracker` owns the active session leases and
the release barrier for cancellation callbacks. `RegistryExecutionAdmission`
implements the per-registry admission policy: immediate refusal accounting,
bounded FIFO queue positions, admission grants, cancellation cleanup and
forwarding a vacant slot to the next pending request. It also rearms an
old completed wake signal when an aborted maintenance window closes while
the caller still has no free slot, preventing a synchronous CPU hot loop. `RegistryAdmissionQueue`
provides the internal queue primitive.

Both policy and registry synchronize on the **same per-registry lock**.
No plugin or physical-host callbacks execute while that lock is held.
The policy calls back into the registry only to validate a compiled catalog
and to publish admission changes to terminal/maintenance listeners. There is
no global semaphore or shared process-wide admission state.

## Public compatibility

All three public constructors remain unchanged. `ConcurrentSessionLimit` and
`AdmissionWaiterLimit` keep their existing behavior, including the maximum
configured values of 4096. The default direct policy still refuses a full
registry immediately with `MM2-E-SESSION-LIMIT`; opt-in
`MacroExecutionOptions.WaitForCapacity` uses bounded FIFO admission and reports
`MM2-E-SESSION-QUEUE-LIMIT` on queue overflow. The two refusal counters are
independent and saturate rather than overflowing.

`ActivitySnapshot()` is observational. A zero pending count does **not** permit
unloading providers; callers must await successful exclusive maintenance or
terminal shutdown. Cancelling one waiter never releases an active session,
and a non-head cancellation never skips the head. When maintenance, unsafe
cleanup or shutdown invalidates admission, **all** queued calls wake and must
revalidate the registry before making host calls. Nothing can reopen a
terminally closed registry.

## Regression evidence

`RegistryAdmissionCoordinatorTests` covers immediate refusal, capacity reuse,
FIFO head cancellation, registry isolation, maintenance invalidation, terminal
shutdown, fast-aborted maintenance and pre-cancel without queue allocation. `CoreConsumerRegistryAdmissionCoordinatorChecks`
uses a project that references **only MiniMacro2.Core** to check full queue
refusal, cancellation reclamation, reuse and permanent shutdown. Existing
`AdmissionQueueTests`, `ExecutionAdmissionOptionsTests` and
`ProviderShutdownTests` are retained as regression coverage for the same
public behavior.

The implementation is an architectural extraction with separately owned
state and responsibilities, **not** a partial-class or generated-line-count
workaround. It is not a new language command or a change to provider permission
policy. The host still controls actual I/O, capability approvals and teardown.
