# CLI reference

`Reactifact.Cli` is packable as a .NET tool with command name `reactifact`:

```bash
dotnet pack src/Reactifact.Cli -o artifacts
dotnet tool install --global --add-source artifacts Reactifact.Cli --prerelease
# or run from source:
dotnet run --project src/Reactifact.Cli -- <command>
```

## `reactifact run`

Runs an `Application`, `CompiledFlow` or `Flow` loaded from an assembly.

```bash
reactifact run --assembly <dll> --type <FullTypeName> [--member <name>]
  [--seed <json> | --seed-file <path> | --seed - | --context <json-file>]
  [--seed-type <FullTypeName>] [--max-runs <n>] [--max-iterations <n>]
  [--trace] [--json]
```

- `--type` accepts a full type name or unique short name; `--member` selects a
  public static property/field/method returning `Application`, `CompiledFlow`
  or `Flow` (auto-detected when unambiguous).
- Input comes from inline JSON, file, stdin (`-`) or a saved context snapshot.
- Exit codes: `0` completed, `3` non-completed outcome (budget/iterations),
  `2` usage/input error, `1` runtime error.

## `reactifact contracts`

Prints static wiring contracts:

```bash
reactifact contracts --assembly <dll> --type <FullTypeName> [--member <name>]
  [--mermaid | --describe]
```

Without flags outputs JSON wiring; `--mermaid` renders a Mermaid flowchart and
`--describe` prints a text graph summary.

## `reactifact traces`

Inspects SQLite trace store (`SqliteTraceStore`):

```bash
reactifact traces --db <sqlite-path> [--latest | --id <trace-id>]
```

Without filters prints all stored traces as JSON.

## `reactifact scenario`

Creates a `TraceScenario` regression scenario from a stored trace:

```bash
reactifact scenario --db <sqlite-path> [--run-id <trace-id>] [--output <path>]
```

Uses the latest trace when `--run-id` is omitted; prints scenario JSON or writes
it to `--output`.

## `reactifact skills`

Lists, shows and installs the bundled coding-agent skills embedded in the CLI
tool:

```bash
reactifact skills list
reactifact skills show <name>
reactifact skills install [names...] [--target agents|claude|opencode|both|all|auto]
                          [--to <dir>] [--force]
```

- Default target `agents` writes to `.agents/skills/`; `claude` and `opencode`
  use `.claude/skills/` and `.opencode/skills/`; `both` = agents + claude;
  `all` = all three; `auto` chooses existing directories and falls back to
  `.agents/skills/`. `--to <dir>` overrides the target; existing skill folders
  are skipped unless `--force` is passed.
- See [Agent skills](skills.md) for the skill list and usage guidance.

## Knowledge tool: `reactifact-knowledge` (`Reactifact.Knowledge.Cli`)

Knowledge ingest commands live in the separate `reactifact-knowledge` tool so
the core `reactifact` tool stays free of AI/knowledge/PostgreSQL dependencies:

```bash
dotnet pack src/Reactifact.Knowledge.Cli -o artifacts
dotnet tool install --global --add-source artifacts Reactifact.Knowledge.Cli --prerelease
reactifact-knowledge sync|jobs ...
```

Manage ingestion jobs with a SQLite or PostgreSQL ledger.

### `sync`

```bash
reactifact-knowledge sync --assembly <dll> --registry <FullTypeName> [--member <name>]
  [--source <id> ...] [--incremental | --full] [--state <path>]
  [--jobs-db <path> | --dsn <postgres-dsn> | --no-ledger]
  [--worker <name>] [--batch-size <n>] [--json]
  [--cron <5-field-expr>] [--tz <zone>]
```

- `--registry` names a type implementing `IPipelineRegistry` (parameterless
  constructor) or a static property/field/method returning `IPipelineRegistry`
  or `IReadOnlyDictionary<string, Func<KnowledgePipeline>>`; use `--member` if
  several members exist.
- Sources default to all registered sources; `--source` is repeatable and
  overrides the default.
- Incremental ingestion is on by default; `--full` forces a full pass.
- Default state path: `.reactifact/knowledge/state.sqlite3`; default jobs DB:
  `.reactifact/knowledge/jobs.sqlite3`.
- `--dsn` uses `PostgresJobLedger`; `--no-ledger` uses `NullJobLedger`.
- `--json` prints report dictionaries; exit `1` when any report is `partial` or
  `failed`.
- `--cron` runs a single-process scheduler accepting 5-field cron expressions
  (`minute hour day month weekday`, supporting `*`, lists, ranges and `/step`);
  `--tz` selects the time zone (default UTC). Press Ctrl+C to stop.

### `jobs`

```bash
reactifact-knowledge jobs [--source <id>] [--status <status>] [--limit <n>]
  [--jobs-db <path> | --dsn <postgres-dsn>] [--json]
```

Lists ledger jobs newest first (default limit 20); human output shows id
prefix, source, status, start time, document/chunk counts and error.

### Environment variables

| Variable | Purpose |
| --- | --- |
| `REACTIFACT_KNOWLEDGE_REGISTRY` | `assembly::Type` fallback for sync |
| `REACTIFACT_KNOWLEDGE_SOURCES` | Comma-separated source ids |
| `REACTIFACT_KNOWLEDGE_STATE` | Docstore path |
| `REACTIFACT_KNOWLEDGE_JOBS_DB` | SQLite ledger path |
| `REACTIFACT_KNOWLEDGE_JOBS_DSN` | PostgreSQL ledger DSN |
| `REACTIFACT_KNOWLEDGE_INCREMENTAL` | `0`/`1` |
| `REACTIFACT_KNOWLEDGE_BATCH_SIZE` | Positive batch size |
| `REACTIFACT_KNOWLEDGE_JSON` | `1` for JSON output |
| `REACTIFACT_KNOWLEDGE_CRON` / `_TZ` | Scheduler expression / time zone |

## Other commands

- `reactifact version` — prints the informational version.
- `reactifact help` — usage summary.
