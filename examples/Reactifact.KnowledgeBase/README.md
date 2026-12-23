# Reactifact.KnowledgeBase

A compact CLI port of Python `examples/knowledge_base/build.py`. It ingests a
local documentation folder with a deterministic embedder, stores incremental
state/cache, and runs a retrieval query.

## Run

```bash
dotnet run --project examples/Reactifact.KnowledgeBase -- \
  --docs examples/Reactifact.Knowledge/docs \
  --db .knowledge-base/knowledge.db \
  --state .knowledge-base/state.json \
  --store json \
  --cache .knowledge-base/embeddings.json \
  --query "how to set up authentication" \
  --top-k 3
```

Omit `--query` to index only. Use `--help` for all options. The example works
fully offline with `HashEmbedder`; a configured embedding/LLM provider can be
supplied through environment variables if you want semantic vectors.

## Layout

| File | Role |
| --- | --- |
| `Program.cs` | Entry point delegating to `KnowledgeBaseApp.RunAsync`. |
| `KnowledgeBaseApp.cs` | Argument parsing, pipeline construction, ingestion and query output. |
| `.env.example` | Optional provider configuration template. |

## See also

- [Knowledge guide](../../docs/en/knowledge.md)
- [CLI reference](../../docs/en/cli.md)
