# Справочник CLI

`Reactifact.Cli` упаковывается как .NET tool с командой `reactifact`:

```bash
dotnet pack src/Reactifact.Cli -o artifacts
dotnet tool install --global --add-source artifacts Reactifact.Cli --prerelease
# или из исходников:
dotnet run --project src/Reactifact.Cli -- <command>
```

## `reactifact run`

Запускает `Application`, `CompiledFlow` или `Flow` из сборки.

```bash
reactifact run --assembly <dll> --type <FullTypeName> [--member <name>]
  [--seed <json> | --seed-file <path> | --seed - | --context <json-file>]
  [--seed-type <FullTypeName>] [--max-runs <n>] [--max-iterations <n>]
  [--trace] [--json]
```

- `--type` принимает полное или уникальное короткое имя; `--member` выбирает
  public static свойство/поле/метод, возвращающий `Application`,
  `CompiledFlow` или `Flow` (автоопределение при однозначности).
- Вход: inline JSON, файл, stdin (`-`) или сохранённый снимок контекста.
- Коды возврата: `0` completed, `3` non-completed (бюджет/итерации), `2`
  ошибка использования/ввода, `1` ошибка runtime.

## `reactifact contracts`

Печатает статические контракты проводки:

```bash
reactifact contracts --assembly <dll> --type <FullTypeName> [--member <name>]
  [--mermaid | --describe]
```

Без флагов — JSON wiring; `--mermaid` рисует Mermaid flowchart, `--describe` —
текстовое описание графа.

## `reactifact traces`

Смотрит SQLite-хранилище трасс (`SqliteTraceStore`):

```bash
reactifact traces --db <sqlite-path> [--latest | --id <trace-id>]
```

Без фильтров печатает все трассы JSON-ом.

## `reactifact scenario`

Создаёт `TraceScenario` из сохранённой трассы:

```bash
reactifact scenario --db <sqlite-path> [--run-id <trace-id>] [--output <path>]
```

Без `--run-id` берёт последнюю трассу; печатает JSON или пишет в `--output`.

## `reactifact skills`

Список, просмотр и установка встроенных skills для кодирующих агентов:

```bash
reactifact skills list
reactifact skills show <name>
reactifact skills install [names...] [--target agents|claude|opencode|both|all|auto]
                          [--to <dir>] [--force]
```

- Цель по умолчанию `agents` пишет в `.agents/skills/`; `claude` и `opencode`
  используют `.claude/skills/` и `.opencode/skills/`; `both` = agents + claude;
  `all` = все три; `auto` выбирает существующие директории (иначе
  `.agents/skills/`). `--to <dir>` переопределяет цель; существующие папки
  skill-ов пропускаются без `--force`.
- См. [Agent skills](skills.md) — список skills и рекомендации по установке.

## Инструмент knowledge: `reactifact-knowledge` (`Reactifact.Knowledge.Cli`)

Команды инжеста вынесены в отдельный инструмент `reactifact-knowledge`, чтобы
основной `reactifact` не тянул AI/knowledge/PostgreSQL зависимости:

```bash
dotnet pack src/Reactifact.Knowledge.Cli -o artifacts
dotnet tool install --global --add-source artifacts Reactifact.Knowledge.Cli --prerelease
reactifact-knowledge sync|jobs ...
```

Управление задачами инжеста с SQLite или PostgreSQL ledger.

### `sync`

```bash
reactifact-knowledge sync --assembly <dll> --registry <FullTypeName> [--member <name>]
  [--source <id> ...] [--incremental | --full] [--state <path>]
  [--jobs-db <path> | --dsn <postgres-dsn> | --no-ledger]
  [--worker <name>] [--batch-size <n>] [--json]
  [--cron <5-field-expr>] [--tz <zone>]
```

- `--registry` — тип с `IPipelineRegistry` (конструктор без параметров) или
  static свойство/поле/метод, возвращающий `IPipelineRegistry` либо
  `IReadOnlyDictionary<string, Func<KnowledgePipeline>>`; при нескольких
  членах укажите `--member`.
- Источники по умолчанию — все из registry; `--source` повторяемый.
- Инкрементальность включена по умолчанию; `--full` форсирует полный проход.
- Пути по умолчанию: state `.reactifact/knowledge/state.sqlite3`, jobs DB
  `.reactifact/knowledge/jobs.sqlite3`.
- `--dsn` использует `PostgresJobLedger`; `--no-ledger` — `NullJobLedger`.
- `--json` печатает отчёты словарями; код `1`, если есть `partial`/`failed`.
- `--cron` — однопроцессный планировщик с 5-польным cron (`minute hour day
  month weekday`, поддержка `*`, списков, диапазонов и `/step`); `--tz` задаёт
  часовой пояс (по умолчанию UTC). Остановка — Ctrl+C.

### `jobs`

```bash
reactifact-knowledge jobs [--source <id>] [--status <status>] [--limit <n>]
  [--jobs-db <path> | --dsn <postgres-dsn>] [--json]
```

Список задач ledger от новых к старым (лимит по умолчанию 20); в человеческом
виде — префикс id, source, status, время старта, docs/chunks и ошибка.

### Переменные окружения

| Переменная | Назначение |
| --- | --- |
| `REACTIFACT_KNOWLEDGE_REGISTRY` | `assembly::Type` для sync |
| `REACTIFACT_KNOWLEDGE_SOURCES` | Источники через запятую |
| `REACTIFACT_KNOWLEDGE_STATE` | Путь docstore |
| `REACTIFACT_KNOWLEDGE_JOBS_DB` | Путь SQLite ledger |
| `REACTIFACT_KNOWLEDGE_JOBS_DSN` | DSN PostgreSQL ledger |
| `REACTIFACT_KNOWLEDGE_INCREMENTAL` | `0`/`1` |
| `REACTIFACT_KNOWLEDGE_BATCH_SIZE` | Размер батча |
| `REACTIFACT_KNOWLEDGE_JSON` | `1` для JSON |
| `REACTIFACT_KNOWLEDGE_CRON` / `_TZ` | Расписание / часовой пояс |

## Остальные команды

- `reactifact version` — информационная версия.
- `reactifact help` — краткая справка.
