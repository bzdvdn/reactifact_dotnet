# ADR 0008: Knowledge/Postgres package split and runtime hardening boundaries

- **Status:** accepted
- **Date:** 2026-12-26
- **Context:** `Reactifact.Postgres` bundled core session/trace/checkpoint stores
  together with `PgVectorIndex`, `PostgresDocumentArchive` and
  `PostgresJobLedger`, forcing a transitive dependency on `Reactifact.Knowledge`
  and `Reactifact.AI` for persistence-only users. Streaming progress channels in
  `/stream` and `ToolLoop.RunEventsAsync` were unbounded, media providers attached
  API auth headers to provider-returned content URLs and created a new `HttpClient`
  per provider, long-lived sessions grew without a history bound, and the test
  suite serialized all tests because a few classes touched process-wide state.

## Decision

1. **Split `Reactifact.Knowledge.Postgres` from `Reactifact.Postgres`.**
   Core PostgreSQL persistence (sessions, checkpoints, traces, tags) lives in
   `Reactifact.Postgres` with no Knowledge/AI dependency. Knowledge stores move to
   `Reactifact.Knowledge.Postgres` (namespace `Reactifact.Knowledge.Postgres`),
   which references both `Reactifact.Postgres` and `Reactifact.Knowledge`.
   `Reactifact.Knowledge.Cli` references the new package. Package-boundary tests
   guard Core, Postgres, Sqlite, AspNetCore, Dashboard and Knowledge.Postgres edges.
2. **Bounded streaming everywhere.** `/stream` uses `StreamBufferCapacity`
   (default 256) with `DropOldest` and delivers the terminal result/error
   separately; `ToolLoop.RunEventsAsync` uses bounded backpressure, linked
   cancellation and bounded producer shutdown/observation.
3. **Safe media downloads.** Provider-returned URLs are validated with
   `OutboundHttpGuard`, downloads use a separate unauthenticated request (no API
   keys/extra headers), responses are byte-limited, and default HTTP clients are
   pooled or guarded instead of per-provider instances.
4. **Session history retention.** `Context.CompactHistory` prunes old commits and
   per-artifact versions while preserving state, `Version` and hashes;
   `ContextSnapshot.BaseVersion` stores the boundary. SQLite now has an append-only
   delta log with snapshot compaction like PostgreSQL; `ChatMemory.KeepCommits` /
   `KeepVersionsPerArtifact` opt into automatic compaction.
5. **Test isolation.** Global-state test classes (environment variables, Console,
   Activity/Meter listeners) run in a `GlobalState` collection with
   `DisableParallelization = true`; the rest of the suite runs in parallel.
   Coverage gates enforce both aggregate and per-package thresholds.

## Consequences

- **Positive:** persistence-only consumers avoid AI/RAG dependencies; slow SSE
  clients and event consumers cannot grow memory without bound; provider secrets
  are not sent to arbitrary content hosts; long-lived chat sessions can bound their
  history; test feedback is faster and coverage regressions are visible per package.
- **Trade-off:** moving knowledge Postgres types is a source-breaking namespace
  change allowed before 1.0. Compacted contexts cannot reconstruct checkpoints
  before `BaseVersion`, while the current state and full re-run semantics from
  seeds remain unchanged.
