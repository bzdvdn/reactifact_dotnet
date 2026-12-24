# Персистентность

Reactifact разделяет сериализацию контекста, хранилища сессий, трасс и
knowledge-хранилища. Опциональные пакеты держат ядро свободным от зависимостей
на БД.

## Сериализация контекста и replay

`ContextSerializer.ToJson/SaveFile/LoadFile` сериализуют снимок контекста
(артефакты, версии, связи, коммиты, события, ожидающие сущности). Перед
загрузкой состояния в новом процессе зарегистрируйте типы payload через
`ArtifactTypes.Register<T>()` или `[ArtifactType("...")]`, чтобы резолвить type
id. `Replay` сверяет записанные трассы/коммиты с сохранённым контекстом и
возвращает `ReplayReport`.

`SessionStoreExtensions` помогают форкать/сравнивать сессии.
`Context.Checkpoints()` и `Context.At(version)` смотрят историю.

## Хранилища сессий

`ISessionStore` хранит полные контексты по id сессии:

| Хранилище | Пакет | Примечания |
| --- | --- | --- |
| `InMemorySessionStore` | Ядро | Тесты/локально. |
| `FileSessionStore` | Ядро | Один файл на сессию в каталоге. |
| `SqliteSessionStore` | Sqlite | Один SQLite-файл. |
| `PostgresSessionStore` | Postgres | JSONB-снимок + append-only `reactifact_session_log` с автоматической компакцией (`compactEvery`, по умолчанию 100), fork/delete/list. Schema по умолчанию `reactifact`; передайте `schema: "public"` или `schema: null` для таблиц без квалификации. |

`ISessionStore.Save/Load/Delete/List` — синхронные legacy-контракты; встроенные
хранилища также реализуют `IAsyncSessionStore`/`IAsyncConcurrentSessionStore`, и
асинхронные хосты должны предпочитать их. Форк и replay-хелперы построены поверх.
Снимки `Context` восстанавливают версии и состояние.

## Хранилища трасс и теги

`ITraceStore` сохраняет `RunTrace`:

- `InMemoryTraceStore` — потокобезопасный, также реализует `ITraceReviewStore`
  с тегами/аннотациями в памяти (веб-примеры/тесты).
- `SqliteTraceStore` (`Reactifact.Sqlite`) — таблица `reactifact_traces` плюс
  durable-теги ревью `reactifact_tags` / `reactifact_run_tags`, заметки,
  цвета, rename/delete и запросы аннотаций (`ITraceReviewStore`).
- `PostgresTraceStore` (`Reactifact.Postgres`) — JSONB-трассы с порядком
  сохранения, опциональной retention `maxTraces`, durable-словарём тегов и
  назначениями (`reactifact_tags`, `reactifact_run_tags`), заметками, цветами,
  rename/delete, запросами аннотаций.
- `IAsyncTraceStore` — асинхронный контракт сохранения трасс, используемый
  runtime; `InMemoryTraceStore`, `SqliteTraceStore` и `PostgresTraceStore` его
  реализуют (SQLite завершается синхронно, так как в SQLite нет async I/O).
- `ITraceReviewStore` позволяет UI/API тегировать запуски и строить
  ревью-корзины (online evaluation ставит `eval` / `eval:failed`).

## Чекпоинты

`ICheckpointStore` хранит один чекпоинт контекста: in-memory и
`PostgresCheckpointStore` (общая schema). Используется для восстановления
daemon/turn.

## PostgreSQL

`Reactifact.Postgres` использует Npgsql 11. Все хранилища поддерживают:

- schema по умолчанию `reactifact`, создаётся по требованию;
- `schema: "public"` или `schema: null` для legacy/search_path таблиц;
- защиту миграции: если legacy-таблицы существуют в текущей schema, но не в
  настроенной, хранилище отказывается создавать пустую schema и объясняет, как
  перенести таблицы;
- валидацию идентификаторов schema/table от инъекций.

Таблицы: `reactifact_sessions`, `reactifact_session_log`,
`reactifact_traces`, `reactifact_tags`, `reactifact_run_tags`,
`reactifact_checkpoints`, `reactifact_schema_migrations`, плюс knowledge
`archived_documents`, `knowledge_jobs` и настраиваемая таблица чанков pgvector.

## Миграции схемы

Каждое SQLite/PostgreSQL-хранилище владеет компонентом в общей таблице-журнале
`reactifact_schema_migrations` (`component`, `version`, `description`,
`applied_at`). При первом обращении применяются только миграции выше
записанной версии в одной транзакции с записью каждой версии, поэтому
повторное открытие базы идемпотентно. Базы до появления журнала обновляются
идемпотентной базовой миграцией (SQLite-хранилище сессий также добавляет
недостающие колонки `revision`/`owner_id`). SQLite-миграции выполняются в одной
транзакции с busy timeout; в PostgreSQL загрузка схемы и миграции берут
транзакционную advisory-блокировку на schema.

Компоненты: `sessions`, `traces`, `checkpoints`, `knowledge.docstore`,
`knowledge.archive`, `knowledge.jobs`, `knowledge.document_archive`,
`knowledge.index.<table>` (SQLite) и `knowledge.pgvector.<table>`
(PostgreSQL).

Интеграционные тесты работают при `REACTIFACT_TEST_POSTGRES`, иначе
возвращаются сразу:

```bash
REACTIFACT_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Database=postgres" \
  dotnet test --filter "FullyQualifiedName~Postgres"
```

## Knowledge-хранилища

- `JsonDocStore` / `SqliteDocStore` хранят отпечатки по источникам/URI и
  историю запусков.
- `SqliteDocumentArchive`, `PostgresDocumentArchive`, `InMemoryDocumentArchive`
  хранят извлечённые `Document` с секциями и metadata и согласуют удалённые URI.
- `SqliteIndex` / `SqliteJobLedger` — в `Reactifact.Knowledge.Sqlite`;
  `PgVectorIndex`, `PostgresDocumentArchive`, `PostgresJobLedger` — в
  `Reactifact.Postgres`.

## Ограничения

- Для восстановления нужна явная регистрация типов payload; JSON-состояние
  считается доверенным вводом, десериализуются только зарегистрированные типы.
- `Context.At(version)` восстанавливает артефакты/версии, но не очередь событий
  и не прямые `Link`, добавленные вне патчей.
- SQLite/File хранилища локальны для процесса; для нескольких воркеров
  используйте PostgreSQL.
