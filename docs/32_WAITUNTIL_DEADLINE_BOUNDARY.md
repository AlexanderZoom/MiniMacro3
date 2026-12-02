# MiniMacro2 — waituntil deadline and callback boundary

`waituntil(condition, timeout, interval = 50ms)` immediately evaluates `condition`
**once**, even for zero timeout. If false, it requests host waits of no more
than the remaining timeout and repeats only while the host monotonic clock
still reports remaining time. After a host wait consumes or overruns the
requested deadline, the evaluator returns `false` **without invoking another
host/plugin predicate**. A true predicate returned only after the deadline is
also `false`. A predicate evaluated before the deadline can still succeed.

The host owns the monotonic clock and can legitimately advance it more than the
requested delay (scheduling jitter, virtual clock or expensive callback). This
behavior does not grant an extra external invocation after expiration. Timeouts
are normal false results; host I/O failures and budget violations retain their
separate error codes. Cancellation remains higher priority than expiration and
still runs the host cleanup boundary. Rejected post-deadline polls do not
consume an extra provider-operation allowance or execute a physical action.

Only a synthetic `IExecutionHost`/`IMonotonicClock` is used to test this
contract; no real keyboard, mouse, FastFingers or native GUI is involved.
Verification: `WaitUntilDeadlineAdmissionTests` (positive/negative/mock E2E),
`CoreConsumerWaitUntilDeadlineChecks` (standalone Core API), alongside existing
`RuntimeClockTests`, `WaitUntilClockSafetyTests` and `HostOperationBudgetTests`.
Do not claim the checks passed without running the .NET test executables.
