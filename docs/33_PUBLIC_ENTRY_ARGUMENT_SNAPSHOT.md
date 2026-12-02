# Public entry argument boundary — bounded snapshot

`MacroRuntime.RunAsync(..., entryArguments: ...)` and
`MacroRuntime.RunWithOptionsAsync(..., MacroExecutionOptions.EntryArguments)`
accept `IReadOnlyList<MacroValue>` from the embedding application. The
application owns the original list; Core owns the **execution snapshot**.

Before registry or physical host admission, Core reads `Count` once and at most
16 indexed elements, exactly once each. It **does not enumerate** the input,
call `ToArray()` on it, or retain the original list for delayed execution.
This prevents an implementation that advertises a one-element list but yields
an unlimited or different enumerable sequence from bypassing the entry quota.

An absent list means zero arguments. A count outside `0..16`, an inconsistent
indexer, or an exception while reading the list yields a redacted
`MacroRunStatus.Faulted` / `MM2-E-ENTRY-ARGS` result. The exception text from
the application-owned collection is not propagated. Already-requested caller
cancellation takes precedence. Each rejected attempt still has a unique run ID
and no host-operation budget charge, callback, or execution lease.

Normal argument validation still follows: unknown entry (`MM2-E-ENTRY`),
wrong count (`MM2-E-ENTRY-ARGS`), and null/Unit values
(`MM2-E-ENTRY-ARGTYPE`) preserve their existing meanings. Caller list and
option mutations **after** the public call return do not change a running
session. The embedding application must not concurrently mutate the options
while initiating the call; neither Core nor the host controls that race.

Acceptance coverage: adversarial count, throwing indexer, divergent/throwing
enumerator, null/Unit, cancellation precedence, and a suspended host wait that
allows changing caller input after the snapshot. `MiniMacro2.CoreConsumer`
checks this contract without linking to Automation or FastFingers.
