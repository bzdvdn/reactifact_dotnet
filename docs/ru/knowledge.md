# Knowledge и RAG

`Reactifact.Knowledge` — code-first пайплайн инжеста и поиска с опциональными
пакетами SQLite, PostgreSQL/pgvector, Qdrant, Chroma и облачных коннекторов. Он
не зависит от реактивного runtime и подключается к нему через источники и шаги
flow.

## Пайплайн

```text
Коннектор ──> RawDocument ──> Экстрактор ──> Document ──> Чанкер ──> Chunk
                                                                      │
              IDocStore (инкрементально) ── DocStore/Archive <──┘     ▼
                                                                  Embedder
                                                                      │
                                           Indexer / KeywordIndexer ──┘
```

```csharp
var pipeline = new KnowledgePipeline(
    new FilesystemConnector("./docs", sourceId: "docs"),
    new HashEmbedder(256),
    extractor: new AutoExtractor(),
    chunker: new SectionsChunker(maxTokens: 400, overlap: 60),
    index: new SqliteIndex(".knowledge/index.db"),
    archive: new SqliteDocumentArchive(".knowledge/archive.db"));

var report = await pipeline.RunAsync(
    incremental: true,
    statePath: ".knowledge/state.sqlite3",
    onError: DocumentErrorMode.Collect,
    documentConcurrency: 4);
```

Опции `KnowledgePipeline`: `sourceId`, ACL-principals, `offload`
(`OffloadPolicy` — выполнение парсеров в thread pool/таймауты) и
`documentConcurrency` (ограниченный параллельный разбор документов с
детерминированным порядком фиксации состояния). `RunAsync` поддерживает
инкрементальный docstore, батчи, режимы ошибок `FailFast`/`Collect`, progress и
отмену. `QueryAsync` — dense или гибридный поиск (RRF), фильтры metadata, ACL
по principals, `minScore`, `maxPerDocument` (разнообразие), MMR и rerank.

### Capture-квитанции при инжесте

Передайте `capture: true` (или `captureStore: ...`, что включает capture) в
`KnowledgePipeline`, чтобы фиксировать шаг извлечения для каждого
изменившегося документа:

```csharp
using Reactifact;
using Reactifact.Knowledge;

var pipeline = new KnowledgePipeline(
    new FilesystemConnector("./docs", sourceId: "docs"),
    new HashEmbedder(16),
    index: new MemoryIndex(),
    archive: archive,
    capture: true,
    captureStore: new FileCaptureStore(".reactifact/knowledge/captures"));
```

Тогда `Document.Metadata["capture"]` содержит `SourceCapture` с SHA-256/размером
сырых `RawDocument`, content type, fingerprint/revision источника, identity и
config-хешем экстрактора и флагом `RawArchived`; архив, чанки и ссылки
`IndexSource` его пробрасывают. При ошибке извлечения с `DocumentErrorMode.Collect`
проваленная capture записывается в `IngestFailure.Capture`, а не скрывается.
Прочитать её можно через `Capture.CaptureFromMetadata(document.Metadata)`.
Это фиксирует воспроизводимость и drift извлечения, но не доказывает, что
интерпретация источника верна.

## Коннекторы

Все реализуют `IConnector`; листинговые также `IListingConnector` для
инкрементальных отпечатков и выборочной загрузки.

| Коннектор | Пакет | Особенности |
| --- | --- | --- |
| `InMemoryConnector` | Knowledge | Статические документы/тесты. |
| `FilesystemConnector` | Knowledge | Рекурсивный обход, фильтр расширений, SHA-256 отпечатки. |
| `HttpConnector` | Knowledge | Явные URL или sitemap (включая вложенные sitemap index), условный листинг. |
| `GitLabConnector` | Knowledge | Проект или группа, globs/excludes, token, ref, даты последнего коммита, пагинация, blob SHA. |
| `ConfluenceConnector` | Knowledge | Spaces/page ids, режим compact card или full storage HTML, allowlist spaces, дочерние страницы (`Never`/`Always`/`Auto` по макросу), strict/lenient ошибки. |
| `S3Connector` | Knowledge.Cloud | AWS SDK v4, ETag-отпечатки, prefix/extensions, пагинация. |
| `GcsConnector` | Knowledge.Cloud | GCS JSON API с bearer token, generation/ETag, пагинация. |
| `AzureBlobConnector` | Knowledge.Cloud | Azure Blob REST с SAS, bearer или SharedKey по ключу аккаунта, XML-пагинация. |
| `WebSource` | Ядро (`Reactifact`) | HTTP-источник для core fan-out с ленивой загрузкой, кэшем и `SourceRef`. |

## Экстракторы

`AutoExtractor` выбирает по content type и суффиксу URI:

| Формат | Экстрактор | Поведение |
| --- | --- | --- |
| Markdown/текст | `MarkdownExtractor` | ATX-заголовки → секции. |
| HTML | `HtmlExtractor` | Пары заголовок/текст, очистка тегов и HTML-сущностей. |
| CSV | `CsvExtractor` | Markdown-таблицы блоками строк. |
| JSON | `JsonExtractor` | Свойства объектов/элементы массивов → секции. |
| XML | `XmlExtractor` | Пути элементов с атрибутами → секции. |
| PDF | `PdfExtractor` | Без зависимостей: `Tj`/`TJ`, `Td`/`T*`, FlateDecode, literal/hex строки; страницы → `Page N`. Сложные кодировки, OCR и зашифрованные/сканированные PDF не поддерживаются. |
| DOCX | `DocxExtractor` | Заголовки/параграфы и таблицы (`Table N`) из OOXML, защита от zip-бомб. |
| XLSX | `XlsxExtractor` | Shared/inline строки, числа, лимиты строк/ячеек, секция на лист. |
| PPTX | `PptxExtractor` | Заголовки слайдов, текст, таблицы, опционально заметки, core title. |

## Чанкинг, эмбеддинги и хранилища

- `AutoChunker` выбирает `SectionsChunker`/`SizeChunker`; `SectionsChunker`
  сохраняет контекст заголовков и token-overlap; `SizeChunker` соблюдает
  лимит символов с перекрытием. Метаданные чанка: `heading`, `section_index`,
  `chunk_index`.
- `HashEmbedder` — детерминированные офлайн-векторы; `ProviderEmbedder` —
  обёртка `IEmbedder` с проверкой размерности; `CachingEmbedder` с
  `InMemoryEmbeddingCache` / `FileEmbeddingCache` (async-путь `IAsyncEmbeddingCache`).
- `PointIds.ChunkPointId` даёт детерминированные UUIDv5 id, поэтому повторный
  инжест обновляет точки, а не дублирует.
- `IDocStore`: `JsonDocStore` (`OpenAsync`, `IAsyncDocStore`), `SqliteDocStore`
  (`IAsyncDocStore`, отпечатки и история запусков).
- `IDocumentArchive`: `InMemoryDocumentArchive`, `SqliteDocumentArchive`,
  `PostgresDocumentArchive` (`Reactifact.Knowledge.Postgres`).
- История `RunRecord` и `IDocStore.Snapshot` питают статус-эндпоинты.

## Индексы

Все реализуют `IIndexer`; гибридные — `IKeywordIndexer`; пакетная запись —
`IBatchIndexer`; подсчёт точек — `ICountableIndex`.

| Индекс | Пакет | Dense | Keyword | Примечания |
| --- | --- | --- | --- | --- |
| `MemoryIndex` | Knowledge | ✔ | BM25 | В процессе, для тестов/малых корпусов. |
| `SqliteIndex` | Knowledge.Sqlite | ✔ | BM25 | Brute-force cosine + JSON metadata/ACL фильтры. |
| `PgVectorIndex` | Knowledge.Postgres | ✔ | PostgreSQL FTS | Колонка pgvector, проверка schema/table/dimension, SQL фильтры metadata/ACL; нужно расширение `vector`. |
| `QdrantIndex` | Knowledge | ✔ | BM25 через scroll | Qdrant REST, автосоздание коллекции, payload-фильтры/ACL, индексы, повторы для 408/429/5xx с `Retry-After`/jitter, TLS `verify`/`caCertificatePath`, async dispose. |
| `ChromaIndex` | Knowledge | ✔ | — | Chroma HTTP v1 API, cosine-коллекция, metadata/ACL фильтры, детерминированные id, async dispose. |

Оба удалённых адаптера реализуют `IAsyncDisposable` (`DisposeAsync`) для
очистки пула соединений; `QdrantIndex` также поддерживает `verify: false` для
доверенных dev-эндпоинтов и `caCertificatePath` для кастомного PEM root CA.

## Эксплуатация задач

`IJobLedger` не даёт двум запускам одного источника идти одновременно и хранит
историю для оператора:

- `SqliteJobLedger` (SQLite WAL, partial unique index) и `PostgresJobLedger`
  (`Reactifact.Knowledge.Postgres`, общая schema для флота воркеров). `NullJobLedger` ничего не пишет.
- `IngestSpec` содержит `SourceId`, `Incremental`, `StatePath`, `BatchSize`.
- `IPipelineRegistry` / `DictionaryPipelineRegistry` строят пайплайн в воркере.
  `KnowledgeJobRunner.RunSpecsAsync` захватывает job, шлёт heartbeat, опрашивает
  отмену, классифицирует ошибки (`transient`/`permanent`), запускает пайплайн и
  завершает/проваливает/отменяет запись ledger.
- `KnowledgeRefresher` — single-flight обновление по старту и интервалу для
  небольших in-process приложений.
- CLI: `reactifact-knowledge sync --assembly <dll> --registry <Type>` и
  `reactifact-knowledge jobs` (см. [CLI](cli.md)).
- Переиспользуемый ASP.NET Core роутер в `Reactifact.Knowledge.AspNetCore`:
  `app.MapKnowledge(docStore, index, ledger, prefix: "/knowledge",
  mapRootApi: true)` монтирует страницу статуса, JSON статуса, список/детали/
  отмену задач и опциональные алиасы `/api/knowledge/*` для любого хоста.

## Bridge, оценка и skills

- `IndexSource` реализует core `ISource` поверх пайплайна/индекса; поиск
  возвращает chunk-refs, resolve раскрывает chunk/section/document. `FromIndex`
  создаёт query-only источник. Доступны `maxPerDocument`, `hybrid`, `principals`.
- `KnowledgeEval.CasesFromDataset` строит `RetrievalCase` из `EvalDataset`
  (по умолчанию string/Query+Relevant или свои селекторы).
- Core-рецепты `AddSearchSources` и `AddMaterializeDoc` монтируют fan-out по
  источникам и ленивую материализацию ref → документ (provenance
  `materialized_from`, reflection или свой `docFactory`, `onError` no-op).
- `IngestStep` + `AddIngestStep` монтируют пайплайн как узел flow,
  возвращающий `IngestReportArtifact` (`ingest:{sourceId}`).
- `SkillLibrary.Load(directory)` парсит Markdown-skills с frontmatter
  (`name`, `description`), `Match` подбирает релевантные навыки.
- `RetrievalCase`, `RetrievalEvaluator`, `RetrievalReport` считают recall,
  precision, MRR, nDCG и hit rate; `KnowledgeEval.EvaluatePipelineAsync`
  оценивает пайплайн с dense/hybrid-опциями.

## Пример Knowledge

`examples/Reactifact.Knowledge` демонстрирует полный поток ассистента:
`UserQuery` → planner → search scout → resolver → evidence builder → verifier
claims → progress evaluator → опциональный детерминированный расчёт по таблице
→ answer builder → answer marker. Используются `[Node]`-методы, `Changes`,
`Linked<T>`/`Updated<T>`, owner-aware `Scope`, SQLite-хранилища, SSE-чат,
UI `/knowledge/` со статусом/задачами, колонки трасс и команда `eval`.

`examples/Reactifact.KnowledgeFormats` генерирует корпус из восьми форматов и
прогоняет его через `AutoExtractor`, `SqliteJobLedger`, `KnowledgeJobRunner` и
гибридный запрос.
