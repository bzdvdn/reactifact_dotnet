# Knowledge and RAG

`Reactifact.Knowledge` is a code-first ingestion and retrieval pipeline with
optional SQLite, PostgreSQL/pgvector, Qdrant, Chroma and cloud packages. It is
independent of the reactive runtime and bridges to it through sources and flow
steps.

## Pipeline

```text
Connector ──> RawDocument ──> Extractor ──> Document ──> Chunker ──> Chunk
                                                                       │
            IDocStore (incremental) ── DocStore/Archive <──┘          ▼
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

`KnowledgePipeline` options include `sourceId`, ACL principals, `offload`
(`OffloadPolicy` for parser thread pool execution/timeouts) and
`documentConcurrency` (bounded parallel document extraction with deterministic
state commit order). `RunAsync` supports incremental docstores, batching,
`FailFast`/`Collect` error modes, progress callbacks and cancellation.
`QueryAsync` supports dense or hybrid retrieval (RRF), metadata filters,
principal/ACL visibility, `minScore`, `maxPerDocument` (diversity),
MMR and reranking.

### Capture receipts for ingestion

Pass `capture: true` (or `captureStore: ...`, which implies it) to
`KnowledgePipeline` to pin the extraction step on every changed document:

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

Each `Document.Metadata["capture"]` then carries a `SourceCapture` with the raw
`RawDocument` SHA-256/size, content type, source fingerprint/revision, extractor
identity/config hash and `RawArchived` flag; the archive, chunks and
`IndexSource` refs propagate it. Failed extraction with
`DocumentErrorMode.Collect` records the failed capture on
`IngestFailure.Capture` instead of hiding the attempt. Read it back with
`Capture.CaptureFromMetadata(document.Metadata)`. This pins reproducibility and
drift of extraction; it does not certify that the source interpretation is
correct.

## Connectors

All connectors implement `IConnector`; listing connectors also implement
`IListingConnector` for incremental listing fingerprints and selective fetch.

| Connector | Package | Notes |
| --- | --- | --- |
| `InMemoryConnector` | Knowledge | Static docs/tests. |
| `FilesystemConnector` | Knowledge | Recursive directory, extension filter, SHA-256 fingerprints. |
| `HttpConnector` | Knowledge | Explicit URLs or sitemap (including nested sitemap indexes), conditional listing. |
| `GitLabConnector` | Knowledge | Project or group subtree, globs/excludes, token, ref, last-commit dates, pagination, blob SHA fingerprints. |
| `ConfluenceConnector` | Knowledge | Spaces/page ids, card or full storage HTML mode, space allowlists, child pages (never/always/auto macro detection), strict/lenient errors. |
| `S3Connector` | Knowledge.Cloud | AWS SDK v4, ETag fingerprints, prefix/extension filters, pagination. |
| `GcsConnector` | Knowledge.Cloud | GCS JSON API with access token/bearer, generation/ETag fingerprints, pagination. |
| `AzureBlobConnector` | Knowledge.Cloud | Azure Blob REST with SAS, bearer token or account-key SharedKey signing, XML pagination. |
| `WebSource` | Core (`Reactifact`) | HTTP source for the core source fan-out with lazy fetching, caching and `SourceRef` results. |

## Extractors

`AutoExtractor` dispatches by content type and URI suffix:

| Format | Extractor | Behaviour |
| --- | --- | --- |
| Markdown/plain text | `MarkdownExtractor` | ATX headings become sections. |
| HTML | `HtmlExtractor` | Heading/body pairs, tag stripping and entity decoding. |
| CSV | `CsvExtractor` | Markdown table sections in row blocks. |
| JSON | `JsonExtractor` | Object properties/array items as heading/body pairs. |
| XML | `XmlExtractor` | Element paths with attributes as sections. |
| PDF | `PdfExtractor` | Dependency-free parser for common content streams (`Tj`/`TJ`, `Td`/`T*`, FlateDecode, literal/hex strings); pages become `Page N`. Complex encodings, OCR and encrypted/scanned PDFs are out of scope. |
| DOCX | `DocxExtractor` | Heading/paragraph sections and tables (`Table N`) from OOXML, with zip-bomb guard. |
| XLSX | `XlsxExtractor` | Shared/inline strings, numeric cells, max rows/cells guards, one section per sheet. |
| PPTX | `PptxExtractor` | Slide titles, text frames, tables and optional speaker notes, core title. |

## Chunking, embeddings and stores

- `AutoChunker` chooses `SectionsChunker`/`SizeChunker`; `SectionsChunker`
  preserves heading context and token overlap; `SizeChunker` enforces char
  budgets with overlap. Chunk metadata includes `heading`, `section_index`,
  `chunk_index`.
- `HashEmbedder` — deterministic offline vectors; `ProviderEmbedder` — wraps
  `IEmbedder` with dimension validation; `CachingEmbedder` with
  `InMemoryEmbeddingCache` / `FileEmbeddingCache` (`IAsyncEmbeddingCache` async path).
- `PointIds.ChunkPointId` produces deterministic UUIDv5 ids so re-ingestion
  updates rather than duplicates.
- `IDocStore`: `JsonDocStore` (`OpenAsync`, `IAsyncDocStore`), `SqliteDocStore`
  (`IAsyncDocStore`, fingerprints + run history).
- `IDocumentArchive`: `InMemoryDocumentArchive`, `SqliteDocumentArchive`,
  `PostgresDocumentArchive` (`Reactifact.Knowledge.Postgres`).
- `RunRecord` history and `IDocStore.Snapshot` power status endpoints.

## Indexes

All indexes implement `IIndexer`; hybrid-capable indexes implement
`IKeywordIndexer`; batch upserts use `IBatchIndexer`; `ICountableIndex` reports
point counts.

| Index | Package | Dense | Keyword | Notes |
| --- | --- | --- | --- | --- |
| `MemoryIndex` | Knowledge | ✔ | BM25 | In-process, ideal for tests/small corpora. |
| `SqliteIndex` | Knowledge.Sqlite | ✔ | BM25 | Brute-force cosine + JSON metadata/ACL filters. |
| `PgVectorIndex` | Knowledge.Postgres | ✔ | PostgreSQL FTS | pgvector column, schema/table/dimension validation, SQL metadata/ACL filters, server-side ranking; requires `vector` extension. |
| `QdrantIndex` | Knowledge | ✔ | BM25 via scroll | Qdrant REST, collection auto-create, filters/ACL payloads, payload indexes, retries for 408/429/5xx with `Retry-After`/jitter, `verify`/`caCertificatePath` TLS options, async dispose. |
| `ChromaIndex` | Knowledge | ✔ | — | Chroma HTTP v1 API, cosine collection, metadata/ACL filtering, deterministic ids, async dispose. |

Both remote adapters implement `IAsyncDisposable` (`DisposeAsync`) for
connection-pool cleanup; `QdrantIndex` also exposes `verify: false` for trusted
development endpoints and `caCertificatePath` for a custom PEM root CA.

## Job operations

For production ingestion, `IJobLedger` prevents two active runs of one source
and keeps an operator view of jobs:

- `SqliteJobLedger` (SQLite file, WAL, partial unique index) and
  `PostgresJobLedger` (`Reactifact.Knowledge.Postgres`, shared worker fleet
  schema). `NullJobLedger` records nothing.
- `IngestSpec` carries `SourceId`, `Incremental`, `StatePath`, `BatchSize`.
- `IPipelineRegistry` / `DictionaryPipelineRegistry` build pipelines inside a
  worker. `KnowledgeJobRunner.RunSpecsAsync` claims jobs, heartbeats, polls
  cancellation, classifies failures (`transient`/`permanent`), runs the
  pipeline and finishes/fails/cancels the ledger row.
- `KnowledgeRefresher` provides single-flight startup + interval refresh for
  small in-process apps.
- CLI: `reactifact-knowledge sync --assembly <dll> --registry <Type>` and
  `reactifact-knowledge jobs` (see [CLI](cli.md)).
- Reusable ASP.NET Core router in `Reactifact.Knowledge.AspNetCore`:
  `app.MapKnowledge(docStore, index, ledger, prefix: "/knowledge",
  mapRootApi: true)` maps the status page, status JSON, job list/detail/cancel
  and optional root `/api/knowledge/*` aliases for any host.

## Bridge, evaluation and skills

- `IndexSource` implements core `ISource` over a pipeline/index; search returns
  chunk refs and resolve expands chunk/section/document text. `FromIndex`
  builds a query-only source. Use `maxPerDocument`, `hybrid`, `principals`, etc.
- `KnowledgeEval.CasesFromDataset` builds `RetrievalCase`s from an
  `EvalDataset` (default string/Query+Relevant conventions or custom selectors).
- Core flow recipes `AddSearchSources` and `AddMaterializeDoc` mount source
  fan-out and lazy ref → document materialization (with `MaterializedFrom`
  provenance, reflection or custom `docFactory`, and `onError` no-op).
- `IngestStep` + `AddIngestStep` mount a pipeline as a flow node returning
  `IngestReportArtifact` (`ingest:{sourceId}`).
- `SkillLibrary.Load(directory)` parses Markdown skills with frontmatter
  (`name`, `description`) and `Match` selects relevant skills for a question.
- `RetrievalCase`, `RetrievalEvaluator`, `RetrievalReport` compute recall,
  precision, MRR, nDCG and hit rate; `KnowledgeEval.EvaluatePipelineAsync`
  evaluates a pipeline with dense/hybrid query options.

## Knowledge example

`examples/Reactifact.Knowledge` demonstrates the complete assistant flow:
`UserQuery` → planner → search scout → resolver → evidence builder → verifier
claims → progress evaluator → optional deterministic spreadsheet calculation →
answer builder → answer marker. It uses `[Node]` methods, `Changes`,
`Linked<T>`/`Updated<T>`, owner-aware `Scope`, SQLite stores, SSE chat,
`/knowledge/` status/jobs UI, trace columns and a retrieval eval command.

`examples/Reactifact.KnowledgeFormats` generates an eight-format corpus and
runs it through `AutoExtractor`, `SqliteJobLedger`, `KnowledgeJobRunner` and a
hybrid query.
