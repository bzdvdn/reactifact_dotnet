# Reactifact.KnowledgeFormats

A production-shaped knowledge ingestion demo. A generated corpus contains eight
formats — Markdown, CSV, JSON, XML, XLSX, DOCX, PPTX and PDF — and runs through
one `KnowledgePipeline` (`AutoExtractor` → `SectionsChunker` → `HashEmbedder` →
`SqliteIndex`) while a `SqliteJobLedger` records the job and a
`KnowledgeJobRunner` claims and finishes it.

```text
generated corpus ──> FilesystemConnector ──> AutoExtractor ──> SqliteIndex
                                                │
                                   SqliteDocumentArchive
                                                │
                       KnowledgeJobRunner ──> SqliteJobLedger
```

## Run

```bash
dotnet run --project examples/Reactifact.KnowledgeFormats
dotnet run --project examples/Reactifact.KnowledgeFormats -- --json
dotnet run --project examples/Reactifact.KnowledgeFormats -- --data /tmp/formats --reset

# /knowledge/ status page + /api/query on http://127.0.0.1:5085
dotnet run --project examples/Reactifact.KnowledgeFormats -- serve
# serve an existing index without an ingest pass
dotnet run --project examples/Reactifact.KnowledgeFormats -- serve --no-ingest --data /tmp/formats
```

The second run is incremental: unchanged documents are skipped while the job
ledger keeps the run history. `serve` reuses the same corpus, SQLite index,
docstore and job ledger and mounts `MapKnowledge` at `/knowledge/`, `/` redirects
there, and `/api/query?q=...&top_k=3&hybrid=true` returns retrieval hits.

## Layout

| File | Role |
| --- | --- |
| `Program.cs` | Entry point delegating to `KnowledgeFormatsExample.RunAsync`. |
| `KnowledgeFormatsExample.cs` | Prepares the corpus/pipeline (`KnowledgeFormatsWorkspace`), runs `KnowledgeJobRunner`, lists ledger jobs and runs a hybrid query. |
| `KnowledgeFormatsWeb.cs` | ASP.NET Core host: `MapKnowledge` status/jobs pages and `/api/query`. |
| `appsettings.json` | Console logging defaults. |

## Notes

- Office files are real OOXML archives generated in code; the PDF extractor
  demonstrates the dependency-free text parser (complex PDF encodings/OCR are
  not supported).
- No network or API key is required.

## See also

- [Knowledge guide](../../docs/en/knowledge.md)
- [CLI `knowledge` commands](../../docs/en/cli.md)
