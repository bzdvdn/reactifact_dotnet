# Changelog

All notable changes to Reactifact for .NET are documented in this file.
Format follows [Keep a Changelog](https://keepachangelog.com/); the project uses
[Semantic Versioning](https://semver.org/).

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
