# Changelog

All notable changes to Reactifact for .NET are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/); the project uses
[Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed

- **CI benchmark guard:** `Reactifact.Benchmarks --check` fails when
  `context.applyPatch(10k artifacts)` exceeds 256 KiB allocated per patch
  (catching accidental full-context copying); the CI smoke job now runs with
  `--check`.
- **CLI decomposition and shared loading helpers:** extracted
  `AssemblyMemberAccess` (`src/Shared`) used by both `reactifact` and
  `reactifact-knowledge`; moved `FlowLoader`/`LoadedFlow`,
  `KnowledgeRegistryLoader` and `CronSchedule` into dedicated files.
- **PDF extractor hardening:** page-tree traversal is iterative (no stack
  overflow on deeply nested/malformed page trees) and FlateDecode streams are
  capped at 8 MiB decoded output (decompression-bomb protection), with tests
  for both cases.
- **Source generator decomposition:** `NodeMethodGenerator` now contains only
  the incremental pipeline; symbol analysis lives in `NodeMethodAnalyzer`,
  source emission in `NodeBinderEmitter`, and models in `NodeMethodModels`.
  Analysis and diagnostics share one `ForAttributeWithMetadataName` pass
  (removing the duplicate `Extract` call for unsupported methods).
- **Dashboard UI service split:** `UiTraceService` is split into core/lifecycle,
  `UiTraceService.Queries.cs` (trace/session/HITL/compare/diagram queries and
  filters) and `UiTraceService.Tags.cs` (annotations/tags/vocabulary/delete).
- **PostgreSQL trace store decomposition:** `PostgresTraceStore` no longer
  serializes every read/write through a process-wide semaphore; schema
  initialization uses a double-checked one-time gate
  (`PostgresTraceSchema` with sync/async ensure/migrate paths), and concurrent
  reads/writes use short connections/transactions. Split the class into partial
  files by responsibility (`Queries`, `Tags`). Added a concurrent-saves
  PostgreSQL integration test.
- **`Chat` streaming backpressure and decomposition:** `Chat.StreamAsync` now
  uses a bounded channel (`ChatConfig.StreamBufferCapacity`, default 256) with
  awaited terminal frames; transient progress frames are dropped when a slow
  consumer fills the buffer instead of growing memory without bound, and
  stopping enumeration cancels the producer. Extracted internal
  `ChatTurnExecutor` (turn load/run/memory/save/error fallback and progress
  mapping), `ChatSessionLocks` (ref-counted per-session gates),
  `ChatSessionStoreAccess` (capability/CAS adapter) and
  `ChatHistoryProjector` (default history projection). Public `Chat` API is
  unchanged except for the new `ChatConfig.StreamBufferCapacity` option.
- **`KnowledgePipeline` decomposition:** public `KnowledgePipeline` is now a
  thin facade over internal `KnowledgeIngestion` (run orchestration/reporting),
  `IngestionPlanner` (connector fetch/listing/incremental diff/ACL),
  `DocumentProcessor` (extraction offload, capture receipts, chunking,
  archiving, embedding, indexing, failure handling) and
  `RetrievalQueryService` (dense/hybrid/RRF/MMR/rerank/per-document caps), with
  `KnowledgeIngestionState` replacing the nested mutable run state. Batching no
  longer uses `Skip(start).Take(size)` (O(N²) on large sources); batch slices
  are copied by index. Public API unchanged; added batch tests for incremental
  listing and non-incremental paths.
- **PostgreSQL session store hardening and decomposition:**
  `PostgresSessionStore` now delegates persistence to an internal
  `PostgresSessionRepository`; session-log deltas and snapshot merging live in
  `SessionDelta`/`SessionDeltaMerger`, where merging uses id/version/commit
  indexes (O(base + deltas) instead of repeated `List.FindIndex`/`Any` scans).
  Schema DDL/migrations moved to `PostgresSessionSchema` and initialization is
  an async, one-time guarded step (`PostgresSchema.EnsureAsync`/`MigrateAsync`).
  The process-wide `SemaphoreSlim` gate was removed from the hot path; different
  sessions run concurrently through short transactions and per-session advisory
  locks, while same-session writes stay serialized by the DB lock. Synchronous
  `ISessionStore` adapters moved to `PostgresSessionStore.Sync.cs` and are
  documented as blocking compatibility shims. Added `SessionDeltaMerger` unit
  tests (multi-delta last-write-wins, delete/recreate, duplicate log entries,
  large base) and a concurrent-different-sessions PostgreSQL integration test.
- **Dashboard security hardening:** dashboard responses now send
  `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
  `Referrer-Policy: no-referrer`, `Cache-Control: no-store` and a restrictive
  `Content-Security-Policy`; `/api/ui/*` JSON mutation endpoints reject bodies
  over 256 KiB with HTTP 413; contracts-page inline script JSON now escapes
  `<`, `>`, `&`, U+2028 and U+2029 (fixing a case/character bypass of the
  previous `</` replacement).
- **Anonymous authorization warning:** `EndpointSecurity` logs a
  `Reactifact.AspNetCore.Security` warning when endpoints are mapped without
  authorization services and without an explicit `RequireAuthorization`
  decision. `MapReactifactTracePages` and `MapReactifactContractsPage` accept
  an optional `requireAuthorization` parameter; `StarterApp` explicitly opts
  out for its local demo and warns at startup, and security/ownership tests
  cover dashboard routes, headers, body limits and template escaping.
- **Dashboard extracted to `Reactifact.AspNetCore.Dashboard` (breaking before 1.0):**
  `UiTraceService`, `UiTraceEndpointMapper`, `UiTraceColumns`, `UiTraceProjection`,
  `ContractsPageHtml`, `HtmlTemplates`, embedded `templates/` and
  `ReactifactPagesEndpointExtensions` moved out of `Reactifact.AspNetCore`.
  `MapReactifact` now maps only `POST /run` and `POST /stream`; hosts that need
  HTML pages reference the new package and call `MapReactifactDashboard` (or
  `MapReactifactTracePages`/`MapReactifactContractsPage` explicitly).
  `ReactifactApiOptions` is non-sealed and keeps API/security options;
  dashboard properties moved to `ReactifactDashboardOptions : ReactifactApiOptions`.
  Added public API snapshot for the new package and updated web examples/tests.
- **Transactional copy-on-write `Context` patches:** `ApplyPatch`/`ApplyPatches`
  no longer clone all artifacts, versions, relations and the order list per
  patch; a private overlay stages only touched state, artifact order uses a
  linked list + node index, and stale-dependency indexing is maintained
  incrementally instead of rebuilding from full commit history. Patch cost is
  now O(touched) rather than O(context size + commits). Added
  `context.applyPatch(10k artifacts)` benchmark and `ContextTransactionTests`
  (rollback, relation chaining, delete+recreate order, stale events, runs).
- **Single-writer run guard:** concurrent `Application.RunAsync` over the same
  `Context` instance throws `InvalidOperationException`; use `Clone()`/`Branch()`
  for parallel exploration.
- **Maintainability refactor:** split `Context`, `Runtime`, `ToolLoop` and
  `UiTraceService` into cohesive partial files (no public API changes).
- **Documentation:** added package maturity tiers and ADRs 0002 (transactional
  context) and 0003 (package maturity / AI strategy).

## [0.1.0-rc.1] — 2026-12-25

First public release candidate of the .NET adaptation. Package version is
`0.1.0-rc.1` (NuGet prerelease; while on 0.x, minor releases may contain
breaking changes). Python parity tracks upstream Reactifact through the v0.46
feature line.

### Added

- **Typed expectations:** `Expectation`, `ExpectationOp`, `ExpectationAction`,
  `ExpectationManifest`, `ExpectationResult`, `ExpectationViolation` and
  `Expectations.BuildManifest`/`Evaluate`. Node registrations accept
  `expectations` and `onExpectationViolation`: `Block` raises before commit,
  `Flag` records an `ExpectationResult` artifact and an `expectation_failed`
  trace decision (`RunTrace.Decisions`). Manifests are seeded into the
  `Context` (including `Chat` sessions) and exposed by
  `AuditReport.ExpectationManifests`/`ExpectationResults` and Markdown receipts.
- **Shared approval lifecycle:** `ApprovalState` moved into core; Support
  example adds pre-registered expectations (`refund-non-negative`,
  `refund-supported-currency`), `SupportReceipt` and
  `GET /api/support/receipt/{sessionId}` plus CLI receipt summaries.
- **MCP server tracing:** `McpServer` accepts `McpTraceConfig` and records
  standalone `RunTrace` records per `tools/call` with `McpToolCall` write
  artifacts, `McpRequestInfo` metadata, optional argument recording,
  sensitive-key masking, redaction, length bounds, error classification and
  `McpTraceColumns.Default()`.
- **Multiple trace dashboards:** `DashboardId` on `ReactifactApiOptions` and
  `MapReactifactTracePages(..., dashboardId)` namespaces browser column/view
  preferences (`reactifact-columns:<id>`, `reactifact-views:<id>`).
- **DevOps example on `[Node]`:** flow nodes use `[Node]` methods instead of
  lambdas; the source generator now supports `Access` injection like the
  reflection binder.
- **Versioned schema migrations:** shared `reactifact_schema_migrations` ledger
  for SQLite and PostgreSQL stores, idempotent baseline upgrades, legacy SQLite
  session column upgrades and per-schema PostgreSQL advisory locks.
- **Async trace persistence:** `IAsyncTraceStore` with `SaveAsync`; runtime
  awaits async stores, logs save failures, and PostgreSQL/SQLite/InMemory trace
  stores implement it. `SqliteSessionStore` sync paths no longer wrap async.
- **Hardening:** secure-by-default authorization/body limits/task bounds on
  `MapA2A`; `Context` mutation guard during generation execution;
  `JsonDefaults.AddTypeInfoResolver` for AOT/source-generated JSON metadata;
  centralized package metadata with symbols (`.snupkg`).
- **Coverage gate and benchmarks:** `scripts/check_coverage.py` (75% line / 60%
  branch minimum in CI) and `benchmarks/Reactifact.Benchmarks` smoke harness.

### Changed

- Package metadata/version centralized in `Directory.Build.props` and
  `src/Directory.Build.props`; all packages versioned `0.1.0-rc.1`.
- Split optional capabilities into dedicated packages so the core and base
  packages stay lean: `Reactifact.Masking.Sqlite`
  (`SqliteDictionaryDetector`), `Reactifact.A2A.AspNetCore` (`MapA2A` server,
  `A2AOptions`) and `Reactifact.Knowledge.Cli` (`reactifact-knowledge` tool;
  `reactifact` now covers `run`, `contracts`, `traces`, `scenario` only).
- `ApprovalState` no longer includes `Legacy`; pre-release legacy canonicalizer
  support was removed before the first public release.

## Development line (pre-release, v0.53)

Previous unpublished development line tracked Python parity through join
ambiguity guards and replay provenance; see repository history and
`docs/en/python-parity.md`.
