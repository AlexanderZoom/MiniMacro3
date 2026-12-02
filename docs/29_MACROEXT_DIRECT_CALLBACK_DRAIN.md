# MacroExt direct-callback drain during provider maintenance

`MacroExtProviderUpdate.BeginAsync` / `BeginAndCancelAsync` close the registry gate,
then the physical host admission gate. Before the update lease is granted, the
host now also waits for direct, unleased MacroExt callback invocations to return.
This includes an outstanding `OnWaitAsync` task, not merely the synchronous
invocation of its event handler. Callback exceptions and cancellation release
that drain accounting in `finally`.

The following direct operations refuse to invoke provider callbacks while host
maintenance or terminal shutdown is active: log output, OCR, pixel and window
queries, rule state/execute/result, legacy key and mouse state queries, and
wait callbacks. Physical keyboard/mouse input was already gated separately.
The owning application must still update event subscriptions and unload DLLs
**only inside the exclusive update window**. The event bridge does not load
plugins, sandbox provider code, or forcibly interrupt noncooperative callbacks.

A provider callback that never completes keeps the maintenance request pending;
its caller may cancel the *wait for maintenance*, which reopens admission, but
that cancellation does not terminate the callback. The host must resolve the
callback before safely unloading its provider. A callback attempting to await
maintenance on its own host is a self-deadlock and is not a supported usage.

New headless Smoke scenarios exercise direct async/sync callback drain,
maintenance cancellation and retry, refusal of ten direct event surfaces,
callback fault/null-task cleanup and cooperative wait cancellation. Their
execution status must be recorded separately from the presence of test code.

Direct input operations (`key`, `type`, `move`, `scroll`, `click` and cleanup)
are also drained before granting maintenance. If a completed input callback
left uncertain held-key or mouse-button state, maintenance still refuses the
update until the host explicitly completes physical recovery. The host does not
silently discard the recovery journal to make unloading possible.
