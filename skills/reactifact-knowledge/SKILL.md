---
name: reactifact-knowledge
description: Ingest and query a maintained document corpus with Reactifact for .NET — KnowledgePipeline, Connectors (Filesystem/HTTP/GitLab/Confluence/S3/GCS/Azure/InMemory), Extractors (Markdown/HTML/CSV/JSON/XML/PDF/DOCX/XLSX/PPTX), chunkers, embedders, indexes (Memory/SQLite/pgvector/Qdrant/Chroma), incremental DocStore, archive, ACL/hybrid retrieval, capture, job ledger, CLI and /knowledge page. Use when building/refreshing a knowledge base, indexing files or wiki pages, scheduling ingestion, or diagnosing retrieval. Not for query-time source fan-out/RAG recipes (reactifact-rag) or LLM/tool loops (reactifact-llm).
---

# Knowledge ingestion and retrieval (.NET)

`Reactifact.Knowledge` is the optional corpus layer. The core is AI- and
database-free; the knowledge pipeline is code-first and package-split:

- `Reactifact.Knowledge` — pipeline, connectors, extractors, chunkers, embedders, indexes, retrieval eval, `IndexSource`, `SkillLibrary`, job runner.
- `Reactifact.Knowledge.Sqlite` — SQLite vector/keyword index, docstore, archive, job ledger.
- `Reactifact.Knowledge.Postgres` — PostgreSQL/pgvector index, document archive, job ledger (core session/trace stores live in `Reactifact.Postgres`).
- `Reactifact.Knowledge.Cloud` — S3, Google Cloud Storage, Azure Blob connectors.
- `Reactifact.Knowledge.AspNetCore` — `MapKnowledge(...)` status/job endpoints.
- `Reactifact.Knowledge.Cli` — `reactifact-knowledge sync|jobs` tool.

## Pipeline

```csharp
using Reactifact.Knowledge;
using Reactifact.Knowledge.Sqlite;

var pipeline = new KnowledgePipeline(
    new FilesystemConnector("./docs", sourceId: "docs"),
    new HashEmbedder(256),                  // or OpenAICompatibleEmbedder via EmbeddingSpec
    extractor: new AutoExtractor(),         // picks Markdown/HTML/CSV/JSON/XML/PDF/DOCX/XLSX/PPTX
    chunker: new SectionsChunker(400, 60),
    index: new SqliteIndex(path: ".knowledge/knowledge.db"),
    archive: new SqliteDocumentArchive(path: ".knowledge/archive.db"),
    documentConcurrency: 2,
    capture: true);

var report = await pipeline.RunAsync(
    incremental: true,
    docStore: new SqliteDocStore(".knowledge/state.sqlite3"),
    onError: DocumentErrorMode.Skip,
    onProgress: p => Console.WriteLine(p),
    cancellationToken: cancellationToken);
var hits = await pipeline.QueryAsync(
    "how to rotate tokens",
    topK: 5,
    hybrid: true,
    principals: ["team:payments"], // ACL
    maxPerDocument: 1,
    rerank: null,
    cancellationToken: cancellationToken);
```

Connectors include InMemory, Filesystem, HTTP, GitLab, Confluence, cloud
(S3/GCS/Azure in `Reactifact.Knowledge.Cloud`). Indexes: Memory, SQLite,
Postgres/pgvector, Qdrant REST, Chroma HTTP v1. `QdrantIndex` supports hybrid
(BM25 via scroll), retries HTTP 408/429/5xx with backoff/`Retry-After`, and
exposes `verify`/`caCertificatePath`; pass `httpPolicy: OutboundHttpPolicy.AllowLocal`
for local Qdrant. `ChromaIndex` is dense-only (HTTP v1). Both implement
`IAsyncDisposable`. `KnowledgePipeline(capture: true)` attaches
`SourceCapture`/`ExtractorIdentity` metadata to documents, chunks and
failures (verify with `Capture.VerifyCaptureBytes`/`VerifyExtraction`).

## Incremental ingestion and operations

- `IDocStore` stores document fingerprints (`SqliteDocStore`): incremental runs
  skip unchanged documents; fingerprints match content/semantic hash.
- `IDocumentArchive` keeps full extracted text/archive; `ICaptureStore` keeps raw
  source bytes. `IJobLedger` (`SqliteJobLedger`, `PostgresJobLedger`) records
  jobs with status/counters/errors; `KnowledgeJobRunner` and
  `KnowledgeRefresher` add batching/cron-like refresh; `MapKnowledge(...)`
  exposes status/jobs endpoints and a self-contained status page.
- CLI (`dotnet tool install --global Reactifact.Knowledge.Cli --prerelease`):

```bash
reactifact-knowledge sync --assembly <dll> --registry <FullTypeName> \
  [--source <id> ...] [--incremental|--full] [--state <path>] \
  [--jobs-db <path> | --dsn <postgres-dsn> | --no-ledger] [--json] \
  [--cron "*/15 * * * *" --tz UTC]
reactifact-knowledge jobs [--source <id>] [--status <status>] [--limit 20]
```

- In a flow, use `AddSearchSources`/`AddMaterializeDoc` with an `IndexSource`
  (query-time) and keep the ingestion statement outside the per-turn flow or in
  a job runner. `SearchHit` carries `SourceUri`/`Score`/`ScoreKind`/metadata;
  verify citations in answers with provenance links.

## Retrieval quality and tests

`RetrievalEvaluator.EvaluateAsync`/`KnowledgeEval.EvaluatePipelineAsync` compute
recall/precision/MRR/nDCG over `RetrievalCase` datasets; run dense vs hybrid and
assert thresholds (the `Reactifact.Knowledge` example's `-- eval` does this).
Tests can use `InMemoryConnector`, `MemoryIndex`, `HashEmbedder`,
`InMemoryDocumentArchive` and `NullJobLedger` with zero network.

## Limits to state honestly

- PDF extraction is a dependency-free parser for common text streams; no OCR,
  encrypted PDFs or complex encodings.
- Cloud connectors use AWS SDK for S3 and REST for GCS/Azure; they remain beta
  integrations — contract-test against your bucket/credentials.
- Qdrant/Chroma/Postgres integrations require a reachable service; pin versions
  and treat connector coverage as integration-tested, not universal.
- Hidden/ACL metadata is enforced only when query `principals`/filters are passed;
  pass them from the authenticated request in production.
