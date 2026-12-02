# Runtime resource reservations

Each execution session has separate quotas for external host operations, requested waits,
UTF-8 string bytes, and log events in a strict sliding 60-second monotonic window.

A built-in `log` reserves **both** one host operation and one log-window slot
in a single validation step inside `HostIoBoundary`, before invoking the host.
A denied log does not invoke the host or consume an operation. Host-operation
exhaustion takes precedence when both quotas are exhausted. A failed host
callback is never retried; the reservation remains consumed.

A `wait` reserves a host operation and its requested duration before invoking
host code. Plugin calls reserve their host-operation allowance before the
callback. Cancellation and the session cleanup contract remain in force.

The sliding window expires entries exactly 60 seconds after their timestamp.
A backward or failing host monotonic clock produces `MM2-E-CLOCK`. Clock
arithmetic uses differences between nonnegative ticks, avoiding overflow
near `TimeSpan.MaxValue`.

Smoke regression coverage: host quota exhaustion, log quota exhaustion,
combined quota precedence, waits mixed with logging, boundary timing,
backward clocks, and near-maximum timestamps. These cases require a native
.NET run before they can be marked PASS.
