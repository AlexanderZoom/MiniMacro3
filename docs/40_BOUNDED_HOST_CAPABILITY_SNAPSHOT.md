# Bounded host capability inspection (independent Core)

The Core public `IExecutionHost.Capabilities` contract is a host-owned
`IReadOnlyCollection<string>`, **not** an implicitly trusted or immutable
security authority. A host may change its inventory between calls. The owner
of the host remains responsible for actual operating-system authorization and
for isolating untrusted plugin DLLs; Core cannot sandbox host code.

Before the first effect of a script using a registered host command, Core
reads one bounded snapshot of the host's advertised capability collection.
The list must contain **at most 512 entries**; `Count` and actual enumeration
length must agree. Enumeration stops immediately on inconsistency (including
one unexpected extra element), cancellation, an invalid capability entry, or
an exception. A fault during preflight results in the redacted
`MM2-E-PREFLIGHT` diagnostic with **zero script effects**. Absence of a needed
capability yields `MM2-E-CAPABILITY`, not a fabricated result. A script that
uses only Core logging does not inspect unrelated host capability metadata.

Before each registered action/function callback, Core takes a fresh bounded
snapshot and checks *all* required capability names against that one local
snapshot. A revoked capability therefore blocks the callback even if an
earlier preflight succeeded. A failure inspecting the host's inventory at this
later boundary is `MM2-E-HOST-CAPABILITY`. It never includes a host exception's
potentially sensitive message. Cooperative cancellation takes precedence.

The bound limits how many entries Core itself reads, **not** how long an
individual host property or iterator step can block. A non-cooperative host
cannot be forcibly made safe by an in-process library; applications must
supply trusted, responsive host implementations. Host snapshots are per-run
and per-invocation; they do not persist or alter `CommandCatalog` fingerprints
or the lifetime of a compiled program.

Smoke and the independent CoreConsumer executable cover normal and maximum
size, inflated and truncated counts, non-terminating enumeration, throwing
metadata, cancellation, post-preflight revocation, and Core-only execution.
The scenarios require successful native execution before they can be marked
PASS or used to change the 76-entry acceptance matrix.
