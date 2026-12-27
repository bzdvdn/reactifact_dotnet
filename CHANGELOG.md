# Changelog

All notable changes to Reactifact for .NET are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/); the project uses
[Semantic Versioning](https://semver.org/).

## [0.1.0-rc.1] — 2026-12-27

First public release candidate of the .NET adaptation. Package version is
`0.1.0-rc.1` (NuGet prerelease; while on 0.x, minor releases may contain
breaking changes). Python parity tracks upstream Reactifact through the v0.46
feature line.

### Added

- **MCP HTTP hosting + `chat_mcp` parity:** new `Reactifact.Mcp.AspNetCore`
  package with `MapMcp` (stateless JSON-RPC-over-HTTP mapping around
  `McpServer`, request-size limits, transport/request metadata and
  secure-by-default authorization). New `Reactifact.ChatMcp` example serves a
  typed chat flow and an MCP server from one process over a shared trace store,
  with separate `chat`/`mcp` scopes and two dashboards (`McpTraceColumns`,
  JSON `{"error": ...}` error classification).
- **Interactive example parity:** `MedicLab` gains interactive HITL steering
  (deepen a hypothesis by index or stop for report), chat/web host with
  round-aware evidence; `Repair` gains interactive design choice and final
  approval HITL, chat/web modes, trace columns and
  `/api/runs/{sessionId}/estimate.csv`; `ForkLab` gains SSE web host and
  Mermaid provenance rendering; `KnowledgeFormats` gains `serve` with
  `/knowledge/` status/jobs and `/api/query`; `Knowledge` gains `ScenarioLab`
  scenarios (`KnowledgeScenarios`: GPU cost, greeting, multi-turn memory);
  `Workspaces` gains optional Basic-auth `/admin/traces` and PostgreSQL trace
  store (`TRACES_DSN`/`REACTIFACT_TRACES_POSTGRES`).
- **Tests/docs:** tests for `MapMcp`, `ChatMcp`, interactive `MedicLab`/`Repair`
  flows and web APIs, `ForkLab` SSE/Mermaid, `KnowledgeFormats serve`,
  `Knowledge` scenarios and `Workspaces` admin/Postgres DSN; package/solution
  docs and parity/gap notes updated (635 tests).
- **Stability contract and quality gates (ADR 0009):** pinned Python upstream
  baseline (v0.46.0) and added EN/RU parity matrices; documented the stateless
  MCP HTTP boundary; expanded package-boundary tests to all package families;
  added `scripts/coverage-baseline.json` + `check_coverage.py --ratchet`;
  added `MapMcp` authorization-scheme integration tests and provider fixture
  tests (Anthropic/Gemini streaming reasoning/errors, Ollama error mapping);
  added `scripts/check_packages.sh` (NuGet pack/consumer/CLI tool install
  smoke), PostgreSQL-enabled coverage baseline, and wired them into CI
  (635 tests).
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
- **Async-first storage and APIs:** expanded `IAsyncTraceStore` with
  `LatestAsync`/`GetAsync`/`ListAsync`/`ClearAsync`; added `IAsyncTraceQueryStore`,
  `IAsyncTraceReviewStore`, `IAsyncKeyValueStore`, `IAsyncCheckpointStore`,
  `ContextSerializer.SaveFileAsync`/`LoadFileAsync` and
  `SessionStoreExtensions.CheckpointsAsync`/`LoadAtAsync`/`ForkAsync`.
  `FileKeyValueStore` performs async file I/O; `MemoryStore` adds
  `DeleteAsync`/`ForgetAsync` and uses async backends; `FileSystemSource`,
  `CsvSource` and `FilesystemConnector` read files asynchronously.
  `KnowledgePipeline` adds sync `Run`/`Query`/`QueryByVector` convenience
  wrappers. Runtime,
  `Chat`, `OnlineEvaluator`, dashboard/Web endpoints, MCP tracing and CLI use
  async store paths; legacy sync-only stores are offloaded via `Task.Run` in
  async adapters. `Chat` adds sync `Invoke`/`History` wrappers and
  `StreamShutdownGrace` bounds stream abort when a step ignores cancellation.
  `FileSessionStore`/`SqliteSessionStore`/`SqliteTraceStore` no longer serialize
  unrelated work behind a global gate (per-session locks, SQLite WAL +
  `busy_timeout`, per-operation connections). Runtime awaits async trace stores
  and logs save failures; added ADR 0007 and `AsyncFirstTests`.
- **Qdrant parity:** `QdrantIndex` retries HTTP 408/429/5xx and transport
  failures with exponential backoff + jitter, honors `Retry-After`, supports
  `verify`/`caCertificatePath` TLS options, implements `IAsyncDisposable`
  (also on `ChromaIndex`), reports `SourceException.StatusCode`, and tolerates
  malformed collection metadata as unknown dimensions. Ported upstream Qdrant
  mock tests into `QdrantIndexTests`.
- **Architecture hardening:** thread-safe `RuntimeResources`; per-session SQLite
  turn locks; `Chat` keeps session locks owned by the turn producer across
  stream aborts; explicit `Application.FlushPendingActionsAsync`/`FlushPendingActions`
  for outbox recovery; configurable `RunConfig.TraceSaveTimeout` (default 2s);
  early `Budget.Validate`/`RunConfig.Validate`; durable trace deletion via
  `IAsyncTraceDeletionStore`; per-response nonce CSP without CDN or inline
  handlers; async Knowledge state/cache (`IAsyncDocStore`, `IAsyncEmbeddingCache`,
  `JsonDocStore.OpenAsync`, `SqliteDocStore` async path); central NuGet package
  management (`Directory.Packages.props`); AOT smoke verifies the generated binder
  and a source-generated JSON snapshot round-trip. `RuntimeResources` freezes
  when attached to an `Application`; `AddReactifactOutboxWorker` adds an optional
  hosted relay over `ISessionStore` with per-session locking, conflict-safe CAS
  saves and persisted failed attempts; dashboard Mermaid is vendored locally
  (`/traces/assets/mermaid.min.js`) with no CDN hop.
- **Hardening:** secure-by-default authorization/body limits/task bounds on
  `MapA2A`; `Context` mutation guard during generation execution;
  `JsonDefaults.AddTypeInfoResolver` for AOT/source-generated JSON metadata;
  centralized package metadata with symbols (`.snupkg`).
- **Coverage gate and benchmarks:** `scripts/check_coverage.py` (75% line / 60%
  branch minimum in CI) and `benchmarks/Reactifact.Benchmarks` smoke harness.
- **Agent skills for coding assistants:** `skills/<name>/SKILL.md` pack with 10
  .NET-specific skills (`reactifact`, `reactifact-agents`, `reactifact-llm`,
  `reactifact-rag`, `reactifact-knowledge`, `reactifact-testing`,
  `reactifact-eval`, `reactifact-observability`, `reactifact-web`,
  `reactifact-migration`), embedded in `Reactifact.Cli`.
  `reactifact skills list|show|install [names...] [--target
  agents|claude|opencode|both|all|auto] [--to <dir>] [--force]` installs into
  `.agents/skills`, `.claude/skills` or `.opencode/skills`. Added
  `docs/en|ru/skills.md`, CLI/README updates, ADR 0006 and structural/CLI tests.
- **`Reactifact.Hosting` DI/options package:** new optional package with
  `AddReactifact(Action<ReactifactOptions>)` / `AddReactifact(Flow, ...)` in
  `Microsoft.Extensions.DependencyInjection`, `ReactifactOptions` (`Flow` or
  `FlowFactory`, `RunConfig`, `TraceStore`, `ConfigureResources`), singleton
  `Application`/`RuntimeResources` registration, host `IServiceProvider`
  fallback for `[FromService]`, and `ILoggerFactory` pickup. Covered by
  `HostingTests` and a new `PublicApi.Reactifact.Hosting.approved.txt`
  snapshot.
- **`Reactifact.Templates` `dotnet new` package:** templates
  `reactifact-agent` (typed console agent with `[Node]` + generator) and
  `reactifact-web` (ASP.NET Core chat + dashboard wired through
  `AddReactifact`), with `ReactifactVersion` parameter, `scripts/check_templates.sh`
  (packs locally, installs into an isolated hive, instantiates/restores/builds
  both templates and runs the agent) and a CI template-smoke step. Packing
  `Reactifact.Generators`/`Reactifact.Templates` no longer fails with `NU5017`
  by disabling empty symbol packages (`IncludeSymbols=false`).

### Changed

- **Package boundaries:** split knowledge PostgreSQL stores out of
  `Reactifact.Postgres` into `Reactifact.Knowledge.Postgres`
  (`PgVectorIndex`, `PostgresDocumentArchive`, `PostgresJobLedger`).
  `Reactifact.Postgres` now contains only core session/checkpoint/trace/tag
  persistence and has no Knowledge or AI dependency; `Reactifact.Knowledge.Cli`
  references the new package. Added package-boundary tests for Core,
  Postgres, Sqlite, AspNetCore, Dashboard and Knowledge.Postgres.
- **Bounded streaming:** `/stream` SSE uses a bounded `DropOldest` progress
  channel (`ReactifactApiOptions.StreamBufferCapacity`, default 256) with
  `X-Accel-Buffering: no`; `ToolLoop.RunEventsAsync` uses bounded backpressure,
  linked cancellation and bounded producer shutdown/observation instead of an
  unbounded channel.
- **Media provider hardening:** image and video content downloads no longer
  attach API keys/auth headers, validate URLs through `OutboundHttpGuard`,
  enforce response byte limits, and default to pooled or guarded `HttpClient`
  instances (also for speech/transcriber/embedding providers) instead of creating
  a new client per provider.
- **Knowledge job runner:** per-ledger-call timeouts, bounded background
  heartbeat/cancellation loop shutdown, and optional `maxConcurrency` for
  parallel specs (`ledgerCallTimeout` default 30s).
- **SQLite session storage:** append-only `reactifact_session_log` delta log
  with automatic snapshot compaction (`compactEvery`, default 100), matching
  PostgreSQL; schema migration `sessions` v2.
- **Context history retention:** `Context.CompactHistory(keepCommits,
  keepVersionsPerArtifact)` prunes old commits and artifact version snapshots
  while preserving active state, version numbers and context hashes;
  `ContextSnapshot.BaseVersion` persists the compaction boundary and
  `ChatMemory.KeepCommits`/`KeepVersionsPerArtifact` apply it to long-lived
  chat sessions. Delta stores force a snapshot rewrite when the boundary changes.
- **Chat/non-stream HTTP:** failed turns carry `error_code`; `/chat` and
  `/api/chat` return HTTP 500 with `error_code: turn_failed` instead of a 200
  fallback when a turn fails.
- **Configuration/tooling:** `RunConfig` is a record and `Application.With*`
  copies it with `with`; `KnowledgePipeline.Signature()` includes extractor
  assembly identity and index signatures; runtime timestamps honor
  `Context.TimeProvider`; `McpStdioTransport` enforces bounded lines, request
  timeouts, JSON-RPC server-request errors, large-response limits and disposal
  guards; aligned `Microsoft.Extensions.*` packages on 11.0.1 and pinned CI SDK
  `10.0.116`.
- **Tests/CI:** global-state test classes are isolated in a non-parallel
  collection instead of disabling parallelization suite-wide; per-package
  coverage thresholds (with PostgreSQL thresholds when
  `REACTIFACT_TEST_POSTGRES` is set) run in CI; added regression tests for media
  download auth stripping/SSRF/limits, bounded SSE, ToolLoop early-stop
  cancellation, SQLite delta compaction, hung ledger timeouts, package
  boundaries and chat failure status codes.

- Package metadata/version centralized in `Directory.Build.props` and
  `src/Directory.Build.props`; all packages versioned `0.1.0-rc.1`.
- Split optional capabilities into dedicated packages so the core and base
  packages stay lean: `Reactifact.Masking.Sqlite`
  (`SqliteDictionaryDetector`), `Reactifact.A2A.AspNetCore` (`MapA2A` server,
  `A2AOptions`) and `Reactifact.Knowledge.Cli` (`reactifact-knowledge` tool;
  `reactifact` now covers `run`, `contracts`, `traces`, `scenario` only).
- `ApprovalState` no longer includes `Legacy`; pre-release legacy canonicalizer
  support was removed before the first public release.
- **Readable example prompts:** prompt constants and request bodies in examples
  use multiline raw string literals (`"""` / interpolated `$"""`) instead of
  `+` concatenated single-line strings. Prompts live in `Prompts/Prompts.cs`
  for DevOps, Support, CodeReview, Workspaces and ForkLab; Knowledge, StarterApp,
  Masking, Crew, Tour and ToolLoopPolicy format dynamic user prompts with
  interpolated raw blocks.
- **Fail-fast node input binding validation:** generated `[Node]` binders now
  require an input binding for non-null `Artifact<T>`/`IArtifact`/many-artifact
  parameters at `Flow.Node` registration time, and the reflection binder throws
  an actionable error when `Inputs.Of(...)` lacks the named binding; nullable
  parameters and `[FromService]` remain allowed. Covered by generator and
  reflection-binder tests.
- **Generator fallback visibility:** `REACTIFACT001` (a `[Node]` method
  skipped by the source generator and bound by reflection) is now a warning
  instead of info; under `TreatWarningsAsErrors` it fails the build unless the
  fallback is fixed or explicitly suppressed (the reflection-binder test suite
  suppresses it deliberately).
- **Canonical README and getting-started quickstarts:** `README.md`,
  `docs/en/getting-started.md` and `docs/ru/getting-started.md` now lead with
  `dotnet new` templates and typed `[Node]` + `Reactifact.Generators` steps
  instead of `NodeContext` lambdas, with a short `Reactifact.Hosting` DI
  snippet and `NodeContext` documented as the escape hatch.
- **Typed `[Node]` authoring as the canonical style across examples (ADR 0005):**
  every flow example now defines its steps as typed `[Node]` methods (with the
  source generator referenced by each example project) instead of
  `NodeContext` lambdas: `Support`, `DevOps`, `Knowledge`, `ApprovalGate`,
  `ChatExample`, `CodeReview`, `Crew`, `Demo`, `FinTechAudit`, `FlowQuickstart`,
  `ForkLab`, `MedicLab`, `Outbox`, `Repair`, `RepoAgent`, `SandboxExample`,
  `StarterApp`, `Tour`, `Workspaces` (only the generic `AgentFlow<TInput,TOutput>`
  helper in `Tour` remains a lambda as an intentional escape hatch).
  `SupportReplyComposer`, `FinTechAuditSteps` and other step helpers no longer
  accept `NodeContext`. `docs/en|ru/core-concepts.md` document typed `[Node]`
  methods as the Python-annotation counterpart and `NodeContext` as the
  low-level escape hatch; ADR 0005 records the decision.
- **Example modularization (Python-upstream layout):** the flat
  `Reactifact.DevOps`, `Reactifact.Support` and `Reactifact.Knowledge` examples
  are split into `Models/`, `Flow/` (assembly only), `Steps/` (node bodies),
  `Domain/`, `Services/`, `Backend/`, `Resources/`, `Chat/`, `Eval/`, `Web/`
  (host, handlers/assets/configuration partials) and `Console/` (CLI modes,
  leaving `Program.cs` minimal). Example-specific file prefixes were dropped
  inside folders (`Flow/Flow.cs`, `Web/Server.cs`, `Steps/Steps.cs`, etc.) while
  keeping public type names and namespaces unchanged, so tests and imports are
  unaffected. `index.html` for all examples with a web UI lives under
  `Web/templates/index.html` (still copied to `devops-web`/`support-web`/
  `knowledge-web`/`starter-web` in the output). READMEs updated.
- **Runtime hardening and hot-path fixes:** deleting a read-tracked artifact now
  emits `ArtifactStale` for dependents in both `ApplyPatch` and direct `Delete`;
  `Context.List(type)` uses a lazily built, mutation-invalidated per-type cache
  instead of scanning every artifact; trace write previews are bounded while
  serializing instead of materializing the full payload JSON; trace-store saves
  have a 30s timeout so a wedged store cannot block a completed run.
- **Session and AI lifecycle fixes:** `Chat.DeleteSession(sessionId)` now takes
  the distributed session lock like its async and owner-scoped peers; SQLite
  session/trace stores set `busy_timeout` per connection and the session store
  enables WAL; providers built by `LLMSpec`/`EmbeddingSpec` share one pooled
  `HttpClient` instead of creating a new client per build; removed no-op
  `AllowAnonymousCheck` and dead binder branch.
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
