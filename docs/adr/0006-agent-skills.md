# ADR 0006: Versioned .NET agent skills embedded in `Reactifact.Cli`

- **Status:** accepted
- **Date:** 2026-12-26
- **Context:** Reactifact for .NET has a distinctive authoring model (typed
  artifacts, reactive `Flow` ports, `[Node]` methods lowered by
  `Reactifact.Generators`, provenance and deterministic replay). Coding agents
  trained on imperative agent SDKs otherwise produce `NodeContext` lambdas,
  legacy helper calls or Python-upstream APIs. The Python upstream already
  ships `SKILL.md` Agent Skills inside its package with an install CLI; the
  .NET port has a runtime `SkillLibrary` for application agents but no
  coding-agent skill pack.

## Decision

1. Ship a .NET-specific skill pack under repository `skills/<name>/SKILL.md`
   (entry `reactifact` plus `agents`, `llm`, `rag`, `knowledge`, `testing`,
   `eval`, `observability`, `web`, `migration`). Skills are not literal copies
   of the Python files: they describe C#/.NET APIs, `dotnet` commands and the
   canonical typed `[Node]` style from ADR 0005.
2. Embed the Markdown files as resources in `Reactifact.Cli` so the installed
   `reactifact` tool version always matches its skills. Add `reactifact skills
   list|show|install [names...] [--target agents|claude|opencode|both|all|auto]
   [--to <dir>] [--force]` with the same target directories as upstream
   (`.agents/skills`, `.claude/skills`, `.opencode/skills`).
3. Validate the pack in CI/tests: required names, frontmatter (`name` matches
   folder, non-empty long `description`), docs links, balanced code fences, and
   `skills list/show/install` behavior (skip/force). Snippets stay aligned with
   compiled examples/docs.
4. Document the pack in `docs/en/skills.md`, `docs/ru/skills.md`, CLI reference
   and README. Keep runtime `SkillLibrary` separate: it is for agents built on
   Reactifact; agent skills guide coding assistants developing applications.

## Consequences

- **Positive:** users can install versioned guidance into any project for
  coding agents; the canonical .NET style and API surface reach agents without
  reading all docs; skills evolve with the CLI and its tests.
- **Trade-off:** skill examples can still drift if not reviewed; only
  structural/CLI checks run in tests today, so future work should compile or
  smoke-test fenced C# snippets as the Python upstream does with Python blocks.
  Adding skills increases the repository surface alongside `Reactifact.Templates`
  and docs.
