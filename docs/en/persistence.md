# Persistence

Reactifact separates context serialization, session storage, trace storage and
knowledge storage. Optional packages keep core free of database dependencies.

## Context serialization and replay

`ContextSerializer.ToJson/SaveFile/LoadFile` serialize a context snapshot
(artifacts, versions, relations, commits, events, pending entries); async code
uses `SaveFileAsync`/`LoadFileAsync`. Before loading persistent state in a new
process, register your payload types with `ArtifactTypes.Register<T>()` or
`[ArtifactType("...")]` so the serializer can resolve type ids. `Replay`
verifies recorded traces/commits against a saved context and produces a
`ReplayReport`.

`SessionStoreExtensions` fork and compare sessions (`Checkpoints`/`LoadAt`/
`Fork` and async `CheckpointsAsync`/`LoadAtAsync`/`ForkAsync`).
`Context.Checkpoints()` and `Context.At(version)` inspect history.
`Context.CompactHistory(keepCommits, keepVersionsPerArtifact)` bounds long-lived
sessions by pruning old commits and per-artifact versions; the current state,
`Version`, hashes and `BaseVersion` boundary are preserved. `ChatMemory` exposes
`KeepCommits`/`KeepVersionsPerArtifact` to apply this automatically after chat
turns; checkpoints before `BaseVersion` are no longer reconstructible.

## Session stores

`ISessionStore` stores full contexts by session id:

| Store | Package | Notes |
| --- | --- | --- |
| `InMemorySessionStore` | Core | Tests/local. |
| `FileSessionStore` | Core | One file per session directory. |
| `SqliteSessionStore` | Sqlite | SQLite snapshot + append-only `reactifact_session_log` delta log with automatic compaction (`compactEvery`, default 100). |
| `PostgresSessionStore` | Postgres | JSONB snapshot + append-only `reactifact_session_log` delta log with automatic compaction (`compactEvery`, default 100), snapshots, fork/delete/list. Schema defaults to `reactifact`; pass `schema: "public"` or `schema: null` for unqualified tables. |

**Async-first:** `ISessionStore.Save/Load/Delete/List` are synchronous
convenience members; async hosts should use `IAsyncSessionStore` /
`IAsyncConcurrentSessionStore` (`LoadAsync`, `SaveAsync`, `TrySaveAsync`,
`DeleteAsync`, `ListAsync`, `LoadVersionedAsync`). `Chat` and HTTP adapters use
the async overloads; legacy sync-only custom stores are offloaded with
`Task.Run` inside async adapters instead of blocking the caller thread.
`FileSessionStore` uses per-session async/file locks and `SqliteSessionStore`
uses WAL + `busy_timeout` with per-operation connections, so unrelated sessions
are not serialized by a process-wide gate. Fork and replay helpers are built on
top. `Context` snapshots restore artifact versions and state.

## Trace stores and tags

`ITraceStore` persists `RunTrace` values:

- `InMemoryTraceStore` — thread-safe, also implements `ITraceReviewStore` with
  in-memory tags/annotations (used by webs/examples/tests).
- `SqliteTraceStore` (`Reactifact.Sqlite`) — `reactifact_traces` table plus
  durable `reactifact_tags` / `reactifact_run_tags` review tags, notes,
  colors, rename/delete and annotation queries (`ITraceReviewStore`).
- `PostgresTraceStore` (`Reactifact.Postgres`) — JSONB trace storage with
  monotonic save order, optional `maxTraces` retention, and durable tag
  vocabulary/assignments (`reactifact_tags`, `reactifact_run_tags`), notes,
  colors, rename/delete, annotation queries.
- `IAsyncTraceStore` is the async persistence contract used by the runtime,
  dashboard, `OnlineEvaluator`, MCP tracing and CLI: `SaveAsync`, `LatestAsync`,
  `GetAsync`, `ListAsync`, `ClearAsync`. `InMemoryTraceStore`,
  `SqliteTraceStore` and `PostgresTraceStore` implement it (SQLite completes
  synchronously because Microsoft.Data.Sqlite has no async I/O).
- `IAsyncTraceQueryStore.QueryAsync` and `IAsyncTraceReviewStore` add
  non-blocking filtered queries and tag/annotation mutations; sync
  `ITraceQueryStore`/`ITraceReviewStore` remain for sync callers. Legacy
  sync-only trace stores work in async code through `TraceStoreExtensions`,
  which offload sync calls with `Task.Run`.
- `ITraceReviewStore` lets the UI/API tag runs, annotate and organize review
  buckets (online evaluation uses `eval` / `eval:failed`).

## Checkpoints

`ICheckpointStore` stores a single context checkpoint (`PostgresCheckpointStore`
in the shared schema, used for daemon/turn recovery). `IAsyncCheckpointStore`
adds `SaveAsync`/`LoadAsync`/`DeleteAsync`, implemented with async Npgsql in
`PostgresCheckpointStore`; sync members remain wrappers for sync callers.

## Key-value stores and memory

`IKeyValueStore` is the sync compatibility contract; `IAsyncKeyValueStore` adds
`GetAsync`/`SetAsync`/`DeleteAsync`/`KeysAsync`. `FileKeyValueStore` performs
truly async file reads/writes behind a semaphore and atomic temp-file moves;
`InMemoryKeyValueStore` and `MemoryStore` implement async-first operations.
`MemoryStore` (`PutAsync`, `GetAsync`, `DeleteAsync`, `ListAsync`,
`SearchAsync`, `ForgetAsync`, `DispatchAsync`) uses the async backend when
available and offloads legacy sync-only backends through `Task.Run`.

## PostgreSQL

`Reactifact.Postgres` (core persistence) and `Reactifact.Knowledge.Postgres`
(knowledge stores) use Npgsql 11. All stores support:

- default schema `reactifact` created on demand;
- `schema: "public"` or `schema: null` for legacy/search-path tables;
- guarded migration: if legacy tables exist in the current schema but none in
  the configured schema, the store refuses to create an empty schema and
  explains how to move the tables;
- schema/table identifier validation to prevent injection.

Tables: `reactifact_sessions`, `reactifact_session_log`,
`reactifact_traces`, `reactifact_tags`, `reactifact_run_tags`,
`reactifact_checkpoints`, `reactifact_schema_migrations` live in
`Reactifact.Postgres`; knowledge tables `archived_documents`, `knowledge_jobs`,
and the configurable pgvector chunks table live in `Reactifact.Knowledge.Postgres`.

## Schema migrations

Every SQLite and PostgreSQL store owns a component in the shared
`reactifact_schema_migrations` ledger (`component`, `version`, `description`,
`applied_at`). On first access the store applies only migrations above the
recorded version inside one transaction and records each applied version, so
reopening an existing database is idempotent. Pre-ledger databases are upgraded
by the idempotent baseline migration (SQLite session stores also add missing
`revision`/`owner_id` columns). SQLite migrations run in one transaction with a
busy timeout; PostgreSQL schema bootstrap and migrations take a per-schema
transaction-scoped advisory lock.

Components: `sessions`, `traces`, `checkpoints`, `knowledge.docstore`,
`knowledge.archive`, `knowledge.jobs`, `knowledge.document_archive`,
`knowledge.index.<table>` (SQLite) and `knowledge.pgvector.<table>`
(PostgreSQL).

Integration tests run when `REACTIFACT_TEST_POSTGRES` is set; otherwise they
return early. Example:

```bash
REACTIFACT_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Database=postgres" \
  dotnet test --filter "FullyQualifiedName~Postgres"
```

## Knowledge stores

- `JsonDocStore` / `SqliteDocStore` persist per-source fingerprints, per-URI
  content/list fingerprints and run history.
- `SqliteDocumentArchive`, `PostgresDocumentArchive`, `InMemoryDocumentArchive`
  keep extracted `Document`s with sections and metadata and reconcile removed
  URIs.
- `SqliteIndex` / `SqliteJobLedger` live in `Reactifact.Knowledge.Sqlite`;
  `PgVectorIndex`, `PostgresDocumentArchive`, `PostgresJobLedger` live in
  `Reactifact.Knowledge.Postgres`.

## Notes and limitations

- Persistent restoration requires explicitly registered payload types; JSON
  state is trusted input and only registered types are deserialized.
- `Context.At(version)` restores artifacts/versions but not the event queue or
  direct `Link` relations added outside patches.
- SQLite/File stores are local-process stores; use PostgreSQL for shared
  multi-worker deployments. `Microsoft.Data.Sqlite` has no true asynchronous
  I/O, so SQLite async methods complete local DB work synchronously on the
  calling thread while keeping the async contract/API shape stable.
