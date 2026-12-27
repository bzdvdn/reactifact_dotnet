# ADR 0009: Stability contract, parity baseline and stateless MCP HTTP

- **Status:** accepted
- **Date:** 2026-12-27
- **Context:** Reactifact for .NET has 25 packages and 635 tests and has closed
  the main application parity gaps (including `Reactifact.ChatMcp` and
  `Reactifact.Mcp.AspNetCore`), but it is still at `0.1.0-rc.1`. Stability
  expectations need to be explicit: which API surface is frozen, how upstream
  parity is tracked, how quality gates prevent regressions, and what the
  newly-added MCP HTTP endpoint does and does not guarantee.

## Decision

1. **Stability contract and tiers.** Core `Reactifact` and
   `Reactifact.Generators` are stable candidates; integrations, AI, storage,
   ASP.NET/MCP adapters and Knowledge/tooling packages remain beta until their
   integration contracts (auth, PostgreSQL, provider fixtures, package install
   smoke) are covered by mandatory CI. Public API snapshots are the merge gate:
   breaking changes are allowed only in 0.x minor releases and must update the
   snapshot plus `CHANGELOG.md`; from 1.0 SemVer applies.
2. **Pinned upstream baseline.** Python parity is measured against
   `bzdvdn/reactifact` **v0.46.0** at commit
   `1a573ab6c16240b4f67c61043b7bde956f2e91d9`. `docs/en/parity-matrix.md` and
   `docs/ru/parity-matrix.md` record each application/tooling area as ported,
   partial or out of scope. New upstream features are added only when the
   parity matrix/ADR is updated; parity is frozen for 1.0 per ADR 0003.
3. **Stateless MCP HTTP mapping.** `Reactifact.Mcp.AspNetCore.MapMcp` exposes a
   single JSON-RPC-over-HTTP POST endpoint (`/mcp` by default) for `McpServer`:
   initialize/list/call requests, `202 Accepted` for notifications, request-size
   limits, transport/request metadata for `McpTraceConfig`, and the same
   secure-by-default authorization convention as other Reactifact endpoints.
   It is intentionally **stateless**: there is no streamable-HTTP session
   manager, `GET` SSE stream, or server-side session lifecycle yet. `McpServer`
   remains transport-independent (stdio and custom transports supported). Adding
   streamable-HTTP sessions/SSE requires a superseding ADR.
4. **Quality ratchet.** Coverage must not regress below the committed
   per-package baseline (`scripts/coverage-baseline.json`) in addition to the
   aggregate/per-package floors. Package boundary tests cover every published
   package family. `MapMcp` and web adapters require an authorization-scheme
   integration test. NuGet/CLI packaging is verified by a package-install smoke
   test from a local feed in CI.
5. **Cross-language compatibility boundary.** Semantic parity is verified with
   golden scenarios (artifact decisions and business outputs), not shared
   persistence. Canonical JSON/context hashes remain .NET-specific; if a
   consumer needs Python receipts, an optional named canonicalizer must be added
   without changing the default profile.

## Consequences

- **Positive:** consumers can distinguish frozen core API from beta
  integrations; parity gaps and intentional differences are explicit; coverage
  and package/install regressions fail CI; MCP HTTP expectations match the
  actual stateless implementation.
- **Trade-off:** some Python features and tooling remain out of scope until
  prioritized; cross-language session/state exchange is still unsupported;
  MCP clients requiring server-side sessions/SSE need a future adapter.
