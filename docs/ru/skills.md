# Agent skills

Reactifact поставляет **Agent Skills** — версионированные `SKILL.md`-файлы,
которые кодирующие агенты (OpenCode, Claude Code, Codex, Cursor, Gemini CLI,
GitHub Copilot, …) подгружают по требованию, чтобы писать код на Reactifact for
.NET так, как задумано. Они лежат в репозитории в `skills/` и встраиваются в
CLI-инструмент `reactifact`, поэтому установленные skills всегда соответствуют
версии инструмента.

Для этой библиотеки это важнее, чем для типичной: парадигма Reactifact
(типизированные версионируемые артефакты, реактивные порты `Flow`, `[Node]`-
методы + source generator, provenance, детерминированный replay) не похожа на
mutation-ориентированные агентные фреймворки, и модель, обученная на них, иначе
напишет императивный код или `NodeContext`-лямбды, воюющие с рантаймом. Skills
кодируют ментальную модель, канонический .NET-стиль (ADR 0005) и типовые
ошибки.

> Runtime-`SkillLibrary` (`Reactifact.Recipes.Skills`) — отдельная возможность:
> она загружает инструкции в форме `SKILL.md` для **агентов, построенных на
> Reactifact**. Набор ниже нужен **кодирующим агентам** при разработке
> приложения.

## Установка

Команды skills доступны в .NET tool `Reactifact.Cli`:

```bash
dotnet tool install --global Reactifact.Cli --prerelease   # или: dotnet run --project src/Reactifact.Cli -- skills ...
reactifact skills list                      # список skills и описаний
reactifact skills show reactifact           # напечатать один SKILL.md
reactifact skills install                   # -> .agents/skills/
reactifact skills install --target both     # .agents + .claude
reactifact skills install --target opencode # .opencode/skills/
reactifact skills install --target auto     # существующие папки, иначе .agents
reactifact skills install reactifact-agents # один skill
reactifact skills install --to ./docs/skills --force
```

`.agents/skills/` — переносимый формат, который читают Codex, Cursor, Gemini
CLI, Copilot и OpenCode; Claude Code также читает `.claude/skills/`, а проекты
OpenCode могут использовать `.opencode/skills/`. Закоммитьте установленную
папку, чтобы у всей команды были одинаковые подсказки.

## Набор skills

| Skill | Для чего |
| --- | --- |
| `reactifact` | Точка входа: ментальная модель, три инварианта, канонический typed `[Node]` + `Flow`, quickstart, рабочий цикл, контракты (`Wiring`/`Describe`/`Mermaid`/`Validate`), routing table и топ-ошибки. Читать первым. |
| `reactifact-agents` | Глубокий авторинг `Flow`: порты/lifecycle-фильтры, `Where`/`Debounce`/`Optional`/`Many`/`Unscoped`, `Case<T>`, `AnyOf`, `Join`, `Scope`, стадии, матрица инъекций `[Node]`, `Changes`/`Effects`, `Linked`/`Updated`, `Human<T>` HITL, `Outbox`, provenance и рецепты. |
| `reactifact-llm` | `Reactifact.AI`: провайдеры/`LLMSpec`, `StructuredLLM`, `ToolLoop`, `AddToolAgent`, `[Tool]`, tool policy/approval, бюджеты/pricer/quota, resilience, raw-string промпты и учёт токенов/стоимости. |
| `reactifact-rag` | Query-time retrieval: `ISource`/`SourceRef`, `FileSystemSource`/`CsvSource`/`WebSource`/`IndexSource`, `AddSearchSources`, `AddMaterializeDoc`, цитаты и runtime-инструкции `SkillLibrary`. |
| `reactifact-knowledge` | Ингестия и операции с корпусом: `KnowledgePipeline`, коннекторы, экстракторы, чанкеры, эмбеддеры, индексы (Memory/SQLite/Postgres/pgvector/Qdrant/Chroma), инкрементальный `DocStore`, архив, capture, job ledger, CLI `reactifact-knowledge` и `MapKnowledge`. |
| `reactifact-testing` | Детерминированные тесты: `ScenarioLab`, стабы/фолты, проверки артефактов/provenance/исхода, golden-снимки, `FakeLLMProvider`, `Replay`, `TraceScenario`, xUnit и проверки generator/reflection. |
| `reactifact-eval` | Оценка качества: `EvalRunner`, JSON/JSONL-датасеты, `Metrics`, `OnlineEvaluator`, `LLMJudge` и CI-гейты качества. |
| `reactifact-observability` | Трассы и `ITraceStore` (InMemory/SQLite/Postgres), `ActivitySource`/`Meter` через `ReactifactTelemetry`, структурированные логи `Reactifact.Logging`/`LogContext`, дашборд, сессии/чекпоинты/replay/branch. |
| `reactifact-web` | Интеграция с ASP.NET Core: `Reactifact.Hosting` `AddReactifact`, `MapReactifact`/`MapReactifactChat`/`MapReactifactDashboard`, chat/SSE/eval-эндпоинты, ownership/авторизация/лимиты тела/редакция и статический UI в `Web/templates`. |
| `reactifact-migration` | Порт с Semantic Kernel, Microsoft Agent Framework, Microsoft.Extensions.AI, LangChain.NET/LangGraph.NET или CrewAI-подобного кода: карта понятий, рецепт миграции и сосуществование. |

## Если агент игнорирует skills

1. Проверьте, что папка есть в проекте, который открыл агент: `skills install`
   без `--target both` пишет только `.agents/skills/`, а Claude Code читает
   `.claude/skills/` (OpenCode — `.opencode/skills/`).
2. Перезапустите сессию после установки: большинство агентов сканируют
   директории skills при старте.
3. Укажите entry-skill явно: «используй скилл `reactifact`». Триггером служит
   `description` во frontmatter — в нём перечислены wiring, contracts, `Flow`,
   `[Node]`, provenance, CI-гейты и другие симптомы, из-за которых агент иначе
   уходит в исходники.
4. Держите установленную копию в version control: устаревшая копия описывает
   старый API и хуже, чем её отсутствие.

## Структура и проверка

Каждый skill — `skills/<name>/SKILL.md` с YAML-frontmatter (`name`,
`description`), затем workflow и .NET-специфичные C#-сниппеты. Тесты
репозитория проверяют обязательные имена, frontmatter, ссылки на docs, баланс
code fences и команды `reactifact skills list/show/install`. Держите сниппеты
синхронизированными с компилируемыми примерами и docs; для промптов
используйте raw-строки (`"""`), а для шагов — typed `[Node]`, а не
`NodeContext`-лямбды.
