# Reactifact.Outbox

The outbox demo: an external side effect is recorded as typed `PendingAction`
state in the same commit as the domain artifact, then performed after commit by
an `IOutboxDispatcher` — exactly once per idempotency key across edits,
retries, duplicate producers, merged branches and replay.

## Run

```bash
dotnet run --project examples/Reactifact.Outbox
```

The deterministic walkthrough covers all seven cases:

1. commit → dispatch (exactly one send);
2. re-derivation after an order edit does not resend;
3. two producers in one generation dedupe to one intent/delivery;
4. two merged branches carrying the same intent deliver once;
5. serialized/replayed state rebuilds `dispatched=1, pending=0` without resend;
6. failed dispatch is recorded as `failed`, then `RetryAction` + run delivers once;
7. an app-owned retrying dispatcher wrapper hides transient errors from runtime.

## Layout

| File | Role |
| --- | --- |
| `Models.cs` | `Order`, `Receipt` and `NotifyPayload` artifacts. |
| `OutboxExample.cs` | Flow (`ProcessOrder` injects `Outbox`), fake dispatchers and seven scenarios. |
| `Steps/Steps.cs` | Typed `[Node]` order steps enqueueing idempotent outbox intents. |
| `Program.cs` | Entry point. |

## See also

- [Security and reliability](../../docs/en/security-and-reliability.md)
- [Core concepts](../../docs/en/core-concepts.md)
