# Opaque provider resource handles

MiniMacro2 does not introduce a generic resource value type in the current
stage. A provider that owns an external resource may represent it with an
**opaque String handle** when a normal MiniMacro2 string is sufficient.

## Contract

A handle's textual representation is provider-private. Scripts may store, pass
and compare it as a string but must not parse fields out of it or construct a
valid handle themselves.

The concrete provider owns:

- resource creation and the handle-to-resource table;
- scope/generation validation;
- the maximum number of live resources;
- stale-handle rejection;
- explicit provider-specific release, for example a future
  `audio_close(handle)`, rather than a universal `resource_release`;
- remaining-resource disposal during provider shutdown;
- any TTL/idle-expiry or recovery rule needed for resources that can survive a
  cancellation race.

## Ownership and transfer

Default ownership is **provider scope**, not the runtime stack frame. Passing a
handle between procedures is therefore ordinary String passing. Passing it
between independent macro runs is permitted only when both executions use the
same concrete provider/store scope and that provider explicitly documents the
resource as shareable.

A handle from another provider instance/scope/generation must fail before an
operation is performed. Reusing a released or expired handle must likewise fail
as stale. A provider must not treat a guessable string as authorization.

Persistence of handles with Shared Data or Storage does not extend the external
resource lifetime. Loading an old string after the provider/resource has gone
away yields a stale handle, not resource resurrection.

## Cancellation and cleanup

The current generic `CommandDescriptor` API gives callbacks the runtime
`CancellationToken`, but it does not offer a provider-neutral hook saying
“dispose this exact resource when this exact run ends”. Creating such a generic
Core resource framework without a concrete provider that needs it would be
premature.

Therefore providers creating resources must define cancellation-safe ownership:
if cancellation races with creation, the provider must either roll creation
back or retain the resource in its bounded provider table so explicit release,
TTL/idle expiry or provider shutdown can recover it. Unbounded orphaning is not
acceptable.

If a future concrete provider requires strict session-owned resources, that
provider is the evidence needed to design a separate additive lifecycle API.

## Provider unload

An opaque handle never grants permission to unload a provider. Existing
`CommandRegistry` maintenance/shutdown/quiescence rules remain authoritative:
all executing callbacks and required cleanup must drain before the owning
application releases the provider/DLL. Stale strings may remain in scripts or
persistent storage after unload; they carry no live resource.

This contract adds no new parser syntax, MacroValueKind, global manager or
FastFingers-specific behavior.
