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
```

The second run is incremental: unchanged documents are skipped while the job
ledger keeps the run history.

## Layout

| File | Role |
| --- | --- |
| `Program.cs` | Entry point delegating to `KnowledgeFormatsExample.RunAsync`. |
| `KnowledgeFormatsExample.cs` | Generates the eight-format corpus, runs `KnowledgeJobRunner`, lists ledger jobs and runs a hybrid query. |
| `appsettings.json` | Console logging defaults. |

## Notes

- Office files are real OOXML archives generated in code; the PDF extractor
  demonstrates the dependency-free text parser (complex PDF encodings/OCR are
  not supported).
- No network or API key is required.

## See also

- [Knowledge guide](../../docs/en/knowledge.md)
- [CLI `knowledge` commands](../../docs/en/cli.md)
