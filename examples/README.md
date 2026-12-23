# Reactifact .NET examples

Each example is a normal .NET console project that targets `net10.0`. The
projects share `examples/Directory.Build.props`, ship `appsettings.json`, and
the web-capable ones include `Properties/launchSettings.json` profiles so they
open and start in Visual Studio, Rider, VS Code and `dotnet run` the same way.

| Example | Project | What it shows |
| --- | --- | --- |
| [Demo](Reactifact.Demo/README.md) | `examples/Reactifact.Demo` | The reproducible, cited finance answer (`reactifact demo` port): typed `Context`, provenance, hashes and traces with no API key. |
| [DevOps](Reactifact.DevOps/README.md) | `examples/Reactifact.DevOps` | Multi-agent DevOps assistant: router, specialist tool agents, HITL clarify/approve, memory, guardrails/authz, SSE web chat, online evaluation, branch/merge demo. |
| [Support](Reactifact.Support/README.md) | `examples/Reactifact.Support` | Northstar support refund agent: typed flow, approval HITL, guardrails, web chat and trace dashboard. |
| [Knowledge](Reactifact.Knowledge/README.md) | `examples/Reactifact.Knowledge` | Full knowledge assistant: multi-source research flow, evidence/claims, deterministic calculations, skills, retrieval eval, CLI/chat/web UI on port 5082. |
| [KnowledgeBase](Reactifact.KnowledgeBase/README.md) | `examples/Reactifact.KnowledgeBase` | Minimal CLI port of `knowledge_base/build.py`: ingest a docs directory and query the index. |
| [KnowledgeFormats](Reactifact.KnowledgeFormats/README.md) | `examples/Reactifact.KnowledgeFormats` | Multi-format corpus (Markdown, CSV, JSON, XML, XLSX, DOCX, PPTX, PDF) ingested through `KnowledgeJobRunner` + `SqliteJobLedger` and queried with hybrid RRF. |

## Run

```bash
dotnet run --project examples/Reactifact.Demo
dotnet run --project examples/Reactifact.DevOps -- web
dotnet run --project examples/Reactifact.Support -- web
dotnet run --project examples/Reactifact.Knowledge -- web
dotnet run --project examples/Reactifact.KnowledgeFormats
dotnet run --project examples/Reactifact.KnowledgeBase -- --docs ./docs --query "refunds"
```

Use a launch profile for the web examples when your IDE/`dotnet run` supports it:

```bash
dotnet run --project examples/Reactifact.DevOps --launch-profile Web
dotnet run --project examples/Reactifact.Knowledge --launch-profile Web
dotnet run --project examples/Reactifact.Support --launch-profile Web
```

## Configuration

All web examples read `Reactifact:AI` and `Reactifact:Logging` from
`appsettings.json` (or user secrets/environment variables) and load `.env`
through `DotEnv.Load()`. Copy `.env.example` to `.env` and fill in a provider
key only if you want live LLM calls; every example has deterministic fallbacks
that run offline. See each example's README for endpoints and options.
