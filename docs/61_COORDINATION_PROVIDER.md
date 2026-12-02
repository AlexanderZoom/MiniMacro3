# MiniMacro2.Coordination — scoped inter-macro coordination

`MiniMacro2.Coordination` is an optional `netstandard2.0` provider for
communication between independently executing MiniMacro2 runs. Core contains no
process-global message bus. A host explicitly creates a `CoordinationStore`
and registers that same store in every registry/run scope that is allowed to
communicate.

## Commands

| Command | Kind | Arguments | Result |
| --- | --- | --- | --- |
| `message_send queue, value` | action | String, any normal value | unit |
| `message_receive(queue)` | function | String | receive-result Dictionary |
| `message_wait(queue, timeout)` | function | String, Duration | receive-result Dictionary |
| `signal_set name` | action | String | unit |
| `signal_reset name` | action | String | unit |
| `signal_is_set(name)` | function | String | Bool |
| `signal_wait(name, timeout)` | function | String, Duration | Bool |

A receive result is deliberately explicit because MiniMacro2 has no `null`
value:

```minimacro
{"received": false}
```

or:

```minimacro
{"received": true, "value": {"job": "render", "id": 42}}
```

The message payload may be any normal immutable MiniMacro2 value: Number,
String, Bool, Duration, Array or Dictionary. `unit` is rejected.

## FIFO and wait semantics

Queues are FIFO. Multiple producers and consumers are thread-safe. A successful
receive removes exactly one message. This is bounded in-memory **at-most-once**
delivery, not a durable broker and not a transaction/ack protocol.

`message_wait` is event-driven. It does not implement a MiniMacro2 polling
loop and does not call `IExecutionHost.WaitAsync`. A runtime cancellation
token cancels a blocked waiter. A waiter removed by cancellation cannot consume
a message submitted later. Timeout returns `{"received": false}` and consumes
nothing.

There is one unavoidable at-most-once race: after a message has been atomically
claimed by a waiter, cancellation can arrive before the runtime accepts the
provider result. The run is then Cancelled and the claimed message is not
requeued. Exactly-once processing would require a different durable
acknowledgement design and is not promised.

## Manual-reset signals

Signals start unset. `signal_set` is idempotent, wakes all current waiters and
keeps the signal set so later waits complete immediately. `signal_reset`
returns it to the unset state and is also idempotent. `signal_wait` returns
`true` when set and `false` on timeout; cancellation never masquerades as
`false`.

An unset signal with no waiters does not need a retained tombstone, preventing
unbounded growth from reset-only names.

## Scope and limits

A store is explicitly host-owned and identified by its `ScopeId`. Sharing the
same store is the authorization decision for inter-run communication; equal
queue/signal strings in different stores are isolated.

Default bounds are 128 queue names, 1024 signal names, 256 retained messages per
queue, 4096 retained messages total, 1024 blocked waiters and 4 MiB retained
message weight. Hard constructor ceilings remain finite: 4096 queue/signal
names, 4096 messages per queue, 65,536 total messages, 4096 waiters and 16 MiB
retained weight. One message is limited to 1 MiB; names are limited to 256
UTF-16 code units / 1024 UTF-8 bytes. Wait timeouts are 0..10 minutes.

Capacity exhaustion raises noncatchable
`MM2-E-PROVIDER-COORD-BUDGET`. Invalid normal data raises catchable
`MM2-E-PROVIDER-COORD-DATA`. User/runtime cancellation stays cancellation.

## Provider identity and metadata

The provider ID is `org.minimacro2.coordination`. Version is bound to the
store scope as `1-<scope hash>`, following the existing scoped Shared Data
pattern. Every export carries rich editor metadata (purpose in descriptor help,
syntax, arguments, return value, executable example and errors), and
`LanguageEditorCatalog.Create` exposes it without invoking provider callbacks.

Example:

```minimacro
# Producer:
message_send "workers", {"action": "download", "id": 42}

# Consumer:
local message = message_wait("workers", 5s)
if message["received"] {
    log text(message["value"]["id"])
}

# Broadcast-style readiness:
signal_set "ready"
log text(signal_wait("ready", 1s))
signal_reset "ready"
```

No Windows, FastFingers, Screen Rule, image or MacroThread behavior exists in
this assembly.
