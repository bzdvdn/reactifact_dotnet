# ADR 0003: Package maturity tiers and AI abstraction strategy

- **Status:** accepted (for the 0.1.x / 1.0 line)
- **Date:** 2026-12-25
- **Context:** The solution ships 25 packages and tracks a Python upstream
  feature line (v0.46–v0.53) while the NuGet version is `0.1.0-rc.1`. Users need
  a clear signal about what is stable, and the project maintains both its own
  `ILLMProvider` layer and a `Microsoft.Extensions.AI` bridge.

## Decision

1. **Maturity tiers are documented, not versioned separately.**
   - Core / stable candidate: `Reactifact`, `Reactifact.Generators`.
   - Supported integrations (beta): ASP.NET Core (API + optional Dashboard),
     `Reactifact.Hosting`, SQLite/PostgreSQL, own AI layer and MEAI bridge,
     logging, masking, MCP and its ASP.NET Core mapping, sandbox, A2A.
   - Knowledge and tooling (beta): Knowledge pipeline/connectors/CLIs, the
     `reactifact` CLI and `Reactifact.Templates` templates.
   All packages keep one lockstep version from `Directory.Build.props`, and the
   README carries the tier table. The tier table is the public contract for
   expectations until 1.0.
2. **Python parity is frozen for 1.0.** New development prioritizes stability,
   documentation and performance of the existing surface over porting further
   upstream features; parity gaps are tracked in `docs/en/python-parity.md`.
3. **Own provider contract stays canonical, MEAI is an adapter.** `ILLMProvider`
   and `ToolLoop` remain the framework contract because they carry budgets,
   approval pauses, tracing and provider-specific accounting. The
   `Reactifact.AI.Microsoft` package adapts `IChatClient` without duplicating
   loop logic; this decision is re-evaluated after 1.0 and any change is recorded
   as a superseding ADR.
4. **Breaking-change policy.** While on `0.x`, breaking public API changes are
   allowed only in minor releases and must update the approved public API
   snapshots plus `CHANGELOG.md`. From 1.0, SemVer applies and public API
   approval tests are the gate.

## Consequences

- **Positive:** users can adopt the core while pinning optional integrations;
  contributors know which surface is frozen; the AI layer does not fork into two
  competing tool loops.
- **Trade-off:** some upstream features and ecosystem integrations will lag
  behind the Python project; optional cloud/vector connectors remain beta until
  they receive dedicated contract tests.
