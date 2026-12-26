# Персистентность

Reactifact разделяет сериализацию контекста, хранилища сессий, трасс и
knowledge-хранилища. Опциональные пакеты держат ядро свободным от зависимостей
на БД.

## Сериализация контекста и replay

`ContextSerializer.ToJson/SaveFile/LoadFile` сериализуют снимок контекста
(артефакты, версии, связи, коммиты, события, ожидающие сущности); асинхронный
код использует `SaveFileAsync`/`LoadFileAsync`. Перед загрузкой состояния в
новом процессе зарегистрируйте типы payload через `ArtifactTypes.Register<T>()`
или `[ArtifactType("...")]`, чтобы резолвить type id. `Replay` сверяет
записанные трассы/коммиты с сохранённым контекстом и возвращает
`ReplayReport`.

`SessionStoreExtensions` помогают форкать/сравнивать сессии
(`Checkpoints`/`LoadAt`/`Fork` и async-версии `CheckpointsAsync`/`LoadAtAsync`/
`ForkAsync`). `Context.Checkpoints()` и `Context.At(version)` смотрят историю.
`Context.CompactHistory(keepCommits, keepVersionsPerArtifact)` ограничивает
размер долгоживущих сессий, удаляя старые коммиты и версии артефактов; текущее
состояние, `Version`, хеши и граница `BaseVersion` сохраняются. `ChatMemory`
предоставляет `KeepCommits`/`KeepVersionsPerArtifact` для автоматического
применения после chat-ходов; чекпоинты раньше `BaseVersion` больше не
восстанавливаются.

## Хранилища сессий

`ISessionStore` хранит полные контексты по id сессии:

| Хранилище | Пакет | Примечания |
| --- | --- | --- |
| `InMemorySessionStore` | Ядро | Тесты/локально. |
| `FileSessionStore` | Ядро | Один файл на сессию в каталоге. |
| `SqliteSessionStore` | Sqlite | SQLite-снимок + append-only `reactifact_session_log` с автоматической компакцией (`compactEvery`, по умолчанию 100). |
| `PostgresSessionStore` | Postgres | JSONB-снимок + append-only `reactifact_session_log` с автоматической компакцией (`compactEvery`, по умолчанию 100), fork/delete/list. Schema по умолчанию `reactifact`; передайте `schema: "public"` или `schema: null` для таблиц без квалификации. |

**Async-first:** `ISessionStore.Save/Load/Delete/List` — синхронные
удобные методы; асинхронные хосты должны использовать `IAsyncSessionStore` /
`IAsyncConcurrentSessionStore` (`LoadAsync`, `SaveAsync`, `TrySaveAsync`,
`DeleteAsync`, `ListAsync`, `LoadVersionedAsync`). `Chat` и HTTP-адаптеры
используют async-перегрузки; legacy синхронные кастомные хранилища
выполняются через `Task.Run` в async-адаптерах и не блокируют поток вызывающего.
`FileSessionStore` использует per-session async/file-блокировки, а
`SqliteSessionStore` — WAL + `busy_timeout` и отдельные соединения, поэтому
несвязанные сессии не сериализуются глобальным gate. Форк и replay-хелперы
построены поверх. Снимки `Context` восстанавливают версии и состояние.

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
- `IAsyncTraceStore` — асинхронный контракт персистентности трасс, используемый
  runtime, дашбордом, `OnlineEvaluator`, MCP tracing и CLI: `SaveAsync`,
  `LatestAsync`, `GetAsync`, `ListAsync`, `ClearAsync`. Его реализуют
  `InMemoryTraceStore`, `SqliteTraceStore` и `PostgresTraceStore` (SQLite
  завершается синхронно, так как в Microsoft.Data.Sqlite нет async I/O).
- `IAsyncTraceQueryStore.QueryAsync` и `IAsyncTraceReviewStore` добавляют
  неблокирующие фильтрованные запросы и изменения тегов/аннотаций; синхронные
  `ITraceQueryStore`/`ITraceReviewStore` остаются для sync-кода. Legacy
  синхронные хранилища трасс работают в async-коде через `TraceStoreExtensions`,
  которые выполняют sync-вызовы через `Task.Run`.
- `ITraceReviewStore` позволяет UI/API тегировать запуски и строить
  ревью-корзины (online evaluation ставит `eval` / `eval:failed`).

## Чекпоинты

`ICheckpointStore` хранит один чекпоинт контекста (`PostgresCheckpointStore` в
общей schema, используется для восстановления daemon/turn). `IAsyncCheckpointStore`
добавляет `SaveAsync`/`LoadAsync`/`DeleteAsync`, реализованные через async
Npgsql в `PostgresCheckpointStore`; синхронные члены остаются wrapper-ами для
sync-кода.

## Key-value и memory

`IKeyValueStore` — синхронный контракт совместимости; `IAsyncKeyValueStore`
добавляет `GetAsync`/`SetAsync`/`DeleteAsync`/`KeysAsync`. `FileKeyValueStore`
выполняет действительно асинхронные файловые чтения/записи за семафором и
атомарным переносом temp-файла; `InMemoryKeyValueStore` и `MemoryStore`
реализуют async-first операции. `MemoryStore` (`PutAsync`, `GetAsync`,
`DeleteAsync`, `ListAsync`, `SearchAsync`, `ForgetAsync`, `DispatchAsync`)
использует async-бэкенд при наличии и выносит legacy sync-бэкенды в `Task.Run`.

## PostgreSQL

`Reactifact.Postgres` (core-персистентность) и `Reactifact.Knowledge.Postgres`
(knowledge-хранилища) используют Npgsql 11. Все хранилища поддерживают:

- schema по умолчанию `reactifact`, создаётся по требованию;
- `schema: "public"` или `schema: null` для legacy/search_path таблиц;
- защиту миграции: если legacy-таблицы существуют в текущей schema, но не в
  настроенной, хранилище отказывается создавать пустую schema и объясняет, как
  перенести таблицы;
- валидацию идентификаторов schema/table от инъекций.

Таблицы: `reactifact_sessions`, `reactifact_session_log`,
`reactifact_traces`, `reactifact_tags`, `reactifact_run_tags`,
`reactifact_checkpoints`, `reactifact_schema_migrations` живут в
`Reactifact.Postgres`; knowledge-таблицы `archived_documents`, `knowledge_jobs`
и настраиваемая таблица чанков pgvector — в `Reactifact.Knowledge.Postgres`.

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
  `Reactifact.Knowledge.Postgres`.

## Ограничения

- Для восстановления нужна явная регистрация типов payload; JSON-состояние
  считается доверенным вводом, десериализуются только зарегистрированные типы.
- `Context.At(version)` восстанавливает артефакты/версии, но не очередь событий
  и не прямые `Link`, добавленные вне патчей.
- SQLite/File хранилища локальны для процесса; для нескольких воркеров
  используйте PostgreSQL. В `Microsoft.Data.Sqlite` нет настоящего async I/O,
  поэтому async-методы SQLite выполняют локальную работу с БД синхронно в
  вызывающем потоке, сохраняя стабильный async-контракт API.
