# ADR 0007: Async-first I/O and storage APIs with sync convenience wrappers

- **Status:** accepted
- **Date:** 2026-12-26
- **Context:** Reactifact runs both in ASP.NET Core / hosted workers and in
  simple console scripts or tests. Earlier storage contracts (`ISessionStore`,
  `ITraceStore`, `IKeyValueStore`, `ICheckpointStore`) were synchronous-first,
  with async interfaces layered on top. That forced async hosts to fall back to
  synchronous calls for trace reads/tagging/review, and several built-in stores
  used a single process-wide lock that serialized unrelated sessions or
  blocked async paths with sync-over-async wrappers.

## Decision

1. **Async is the primary I/O contract.** Every storage capability has an async
   interface or async members, cancellation tokens, and a native async
   implementation in built-in stores:
   - `IAsyncSessionStore` / `IAsyncConcurrentSessionStore`, plus
     `CheckpointsAsync`/`LoadAtAsync`/`ForkAsync` helpers;
   - `IAsyncTraceStore` (`SaveAsync`, `LatestAsync`, `GetAsync`, `ListAsync`,
     `ClearAsync`), `IAsyncTraceQueryStore.QueryAsync`,
     `IAsyncTraceReviewStore` (tags/annotations);
   - `IAsyncKeyValueStore` and `IAsyncCheckpointStore`;
   - `ContextSerializer.SaveFileAsync`/`LoadFileAsync`.
   Runtime, `Chat`, `OnlineEvaluator`, dashboard endpoints, MCP tracing and the
   CLI use the async members in async paths.
2. **Synchronous members are convenience wrappers.** Built-in sync members
   remain for console/test ergonomics; they either use native sync I/O (for
   example in-memory) or explicitly block once on the async implementation
   (for example PostgreSQL sync session/trace methods). Sync wrappers are
   never called from async code paths internally. Extension adapters
   (`TraceStoreExtensions`, `KeyValueStoreExtensions`) offload legacy
   synchronous-only stores with `Task.Run` so an async caller does not block its
   thread on a sync-only dependency.
3. **No global gate around I/O.** `FileSessionStore` uses a per-session async
   keyed lock plus per-session cross-process file locks. `SqliteSessionStore`
   and `SqliteTraceStore` rely on SQLite WAL + `busy_timeout` and per-operation
   connections instead of a process-wide mutex; optimistic revisions preserve
   compare-and-set semantics.
4. **Streaming abort is bounded.** `ChatConfig.StreamShutdownGrace` bounds how
   long disposing/cancelling a `Chat.StreamAsync` enumerator waits for a turn
   producer that ignores cancellation.

## Consequences

- **Positive:** ASP.NET Core, hosted workers, `OnlineEvaluator` and the trace
  dashboard never synchronously block on database/file I/O; unrelated sessions
  proceed concurrently; sync callers keep a simple API without duplicating
  business logic.
- **Trade-off:** legacy sync-only third-party stores still execute
  synchronously, but on a thread-pool thread rather than blocking the async
  caller. Adding members to async interfaces is a source-breaking change for
  pre-release custom implementers; `IAsyncTraceQueryStore`/
  `IAsyncTraceReviewStore`/`IAsyncKeyValueStore`/`IAsyncCheckpointStore` are
  separate contracts so simple implementations stay small. SQLite async methods
  complete synchronously because Microsoft.Data.Sqlite has no asynchronous I/O;
  local SQLite work is small and the interfaces keep the async shape stable if a
  truly async provider is adopted later.
