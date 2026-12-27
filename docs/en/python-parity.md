# Python parity

Reactifact for .NET is a port of the Python framework
[bzdvdn/reactifact](https://github.com/bzdvdn/reactifact). It follows the
Python runtime semantics while using idiomatic C#/.NET types, analyzers and
package boundaries. The pinned upstream baseline and per-area status are in the
[parity matrix](parity-matrix.md) (ADR 0009).

## Conceptual mapping

| Python | .NET |
| --- | --- |
| `class Question(BaseModel)` | `record Question(...)` + `System.Text.Json` |
| `flow.input(Question)` | `flow.Input<Question>()` |
| `flow.node(fn, inputs={...})` | `flow.Node<TOut>("name", fn, Inputs.Of(...))`, `[Node]` methods + source generator |
| `port.created/.updated/.changed/.deleted` | `.Created()`, `.Updated()`, `.Changed()`, `.Deleted()` |
| `port.readonly()/where()/debounce()/subclasses()` | `.Readonly()`, `.Where(...)`, `.Debounce()`, `.Subclasses()` |
| `T \| None` | `.Optional()` + `ctx.TryGet<T>(port)` |
| `list[Artifact[T]]` | `.Many()` + `ctx.GetAll<T>(port)` |
| `Linked(value, links=...)` | `Linked<T>` / `NodeOutput.Create(value, id, links)` |
| `Updated[T]`, `Human[T]`, `Outbox[T]`, `None` | `Updated<T>`, `NodeOutput.Human<T>`, `NodeOutput.Outbox<T>`, `NodeOutput<T>.None` |
| `effects.create/update/...` | `Changes` facade or `ctx.Effects.*` |
| `flow.compile(config)` → `Application` | `flow.BuildApplication(config)` / `Compile().CreateApplication(config)` |
| `Scope(field, Model)` | `Scope.ByField("field").WithOwner<T>()` |
| `Branch`/`Merge` | `Context.Branch()`/`Merge(other, policy, resolvers)` |
| `PendingQuestion` + resume | `PendingQuestion`, `ctx.Ask<T>`, `Context.ResolveQuestion`, `Chat` pending answer |
| `Outbox[T]` + dispatcher | `PendingAction`, `IOutboxDispatcher`, `OutboxRetryPolicy` |
| `ScenarioLab` / traces / eval | `ScenarioLab`, `RunTrace`, `EvalRunner`, `OnlineEvaluator` |
| Python knowledge pipeline | `Reactifact.Knowledge` + `.Sqlite`/`.Postgres`/`.Cloud` |
| Python `knowledge sync/jobs` CLI | `reactifact knowledge sync|jobs` |
| Python FastAPI traces/chat | `Reactifact.AspNetCore` endpoints + optional `Reactifact.AspNetCore.Dashboard` templates/pages |

## Completed parity (v0.53)

- **Core runtime:** typed artifacts/context/patches/commits, optimistic
  concurrency, canonical JSON/hashes, provenance/`Why`/`Sources`, reactive flows
  with ports/stages/debounce/AnyOf/Join/Scope, deterministic parallel
  generations, budgets, fail-loud/isolated errors, HITL, outbox with retry,
  runtime resources/DI, `Changes`, `Linked<T>`, `Updated<T>`, `[Node]` binder +
  source generator, `WebSource`, branch/merge with per-type resolvers.
- **AI:** own provider layer (OpenAI-compatible/Anthropic/Gemini/Ollama),
  streaming, tool loop, typed events, tool policy/catalog/deferred groups,
  observations compaction, structured output, `LLMSpec`/`EmbeddingSpec`/`DotEnv`,
  resilient wrappers, `AddToolAgent` HITL, legacy Microsoft.Extensions.AI bridge,
  prompt masking.
- **AI production hardening (v0.47):** `Pricer`/`Pricing`/`UsageTracker`,
  `Quota`/`QuotaTracker`/`IQuotaStore`, token/cost budgets and outcomes on
  runtime and `ToolLoop`, `AccountedLLMProvider`, async `OnlineEvalMetric`,
  `LLMJudge`, parallel `EvalRunner` and JSON/JSONL `EvalDatasetJson` loading.
- **Recipes and examples parity (v0.48):** `PlanExecute`, `MapReduce`,
  `ReflectionLoop` and `Swarm` flow recipes; `Reactifact.Sandbox` package
  (fake and Docker/Podman backends, `SandboxTool`); examples `Crew`, `Tour`,
  `MedicLab`, `Repair`, `CodeReview`, `ForkLab` and `Workspaces`.
- **Audit hardening (v0.48.1):** `Audit.BuildReport` receipts with provenance,
  per-artifact hashes, source locators and `CodeVersion`/`ModelId`/
  `PromptVersion`/`Metadata` markers (JSON/Markdown); hardened Support example
  with business-keyed refund ids, approval decision-hash binding + TTL and
  stale/expired approval rejection; SQLite trace store runs in WAL mode.
- **Remaining examples (v0.49):** `FinTechAudit` (audit receipt + reproducible
  hash), `SandboxExample` (fake/Docker code execution), `StarterApp`
  (structured/RAG/tools/chat/traces host) and `RepoAgent` (approval-gated
  destructive commit).
- **A2A and media providers (v0.50):** `Reactifact.A2A` package (JSON-RPC 0.3
  client, Agent Card/JSON-RPC server router, task store, SSE streaming,
  `A2AAgentTool` and `AddRemoteAgent` HITL node) and media
  `IImageProvider`/`OpenAICompatibleImageProvider`,
  `ISpeechProvider`/`OpenAICompatibleSpeechProvider`,
  `ITranscriberProvider`/`OpenAICompatibleTranscriber` plus environment
  factories.
- **Video and small examples (v0.51):** `VideoProvider` (Sora, Runway, Luma,
  OpenRouter; submit/poll/download + env factory) and examples
  `FlowQuickstart`, `ApprovalGate`, `ChatExample`, `ToolLoopPolicy`.
- **Capture, audit and calibration (v0.52):** `SourceCapture`/
  `ExtractorIdentity`/`ResolvedSource`/`CaptureStore` (`InMemoryCaptureStore`,
  `FileCaptureStore`), `Capture.VerifyCaptureBytes`/`VerifyExtraction`/
  `VerifyAttestation`, duplicate-key/output collision flags,
  `CaptureFromMetadata`; `ISource.ResolveCapturedAsync`/`CaptureIdentity` with
  raw bytes/revision for filesystem, CSV and web sources;
  `AddMaterializeDoc(..., capture: true)` and knowledge-pipeline capture
  propagation into document/archive/chunks/index refs/failures;
  `AuditReport` hash schema (`HashAlgorithm`/`HashCanonicalization`/`HashScope`),
  `CodeVersionDirty`, capture receipts, replay records and named
  canonicalizers; `FixtureCase`/`FixtureManifest`/`CalibrationReport`/
  `CalibrateExtractorAsync`; FinTechAudit captures; hardened Support example
  (`refund:{order_id}`, decision-hash algorithm/canonicalization tags,
  `ApprovalState` incl. `Unverifiable`, `ApprovalHashCanonicalization`,
  strict numeric/currency token validation).
- **Join ambiguity and replay provenance (v0.53):** duplicate artifact-type
  rejection in `Flow.Join`; fail-loud `AmbiguousJoinError` before commit with
  candidates/node/event/run/generation/context hash and `ToDictionary()`;
  opt-in `JoinDuplicatePolicy.LatestBy(...)`/`FromSelector(...)`;
  `Replay.VerifyState`/`ReplayStateMismatch`/`ReplayDrift` and
  `Replay.RecordProvenance` with `AuditReport.Replays`; `Flow.Warnings()`
  (`join_multiple_producers`); same-Context pending-generation retry for an
  ambiguous join.
- **Web/UI:** Python-parity `/traces`, `/sessions`, `/hitl`, `/contracts`,
  trace columns, tags/annotations, comparison/export, trace redaction, canonical
  chat SSE `/api/chat/stream` and `/api/runs/{sid}`, online-eval endpoints.
- **Persistence:** context serializer, replay, in-memory/file/SQLite/PostgreSQL
  session stores (append log + compaction), SQLite/PostgreSQL trace stores with
  durable tags, PostgreSQL checkpoints.
- **Knowledge:** full pipeline (connectors/extractors/chunkers/embedders/
  indexes/rerank/docstore/archive), retrieval eval, `IndexSource`, `IngestStep`,
  skills, SQLite/PostgreSQL stores, pgvector, Qdrant REST, Chroma HTTP v1,
  GitLab/Confluence/cloud connectors, PDF/DOCX/XLSX/PPTX extractors, job
  ledger/runner/refresher/CLI/web job API, reusable `MapKnowledge` router,
  `AddSearchSources`/`AddMaterializeDoc`, `CasesFromDataset`, SQLite durable
  trace tags, incremental state, MMR/max-per-doc/ACL.
- **App parity follow-up (post-v0.53):** `Reactifact.Mcp.AspNetCore.MapMcp`
  JSON-RPC-over-HTTP endpoint; `Reactifact.ChatMcp` (chat + MCP in one process,
  `chat`/`mcp` scopes, two dashboards, error classification); interactive
  `MedicLab` chat/web with HITL deepen/stop steering; interactive `Repair`
  chat/web with design choice, approval HITL and estimate CSV; `ForkLab` SSE
  web + Mermaid provenance; `KnowledgeFormats serve` (`/knowledge/` +
  `/api/query`); `KnowledgeScenarios` (GPU cost, greeting, memory); `Workspaces`
  optional Basic-auth `/admin/traces` and Postgres trace store (`TRACES_DSN`).
- **DevOps/Support/Knowledge examples:** ported flows, HITL, guardrails/authz,
  memory, tools, chat/web, trace columns, online evaluation, branches demo.
  Also `Reactifact.Outbox` (idempotent dispatch cases), `Reactifact.Masking`
  (prompt masking free-text/typed report), `Reactifact.CodeReview` (diff
  review), `Reactifact.ForkLab` (branch/merge research) and
  `Reactifact.Workspaces` (multi-app scoped trace dashboards).

- **Typed expectations, shared approval state, MCP tracing and multi-dashboard (0.46 parity):**
  `Expectation`/`ExpectationOp`/`ExpectationAction`/`ExpectationManifest`/
  `ExpectationResult`/`ExpectationViolation` with pre-commit BLOCK/FLAG checks,
  manifest seeding and `AuditReport` fields; shared `ApprovalState` moved into
  core; standalone MCP server call traces
  (`McpTraceConfig`, `McpRequestInfo`, `McpToolCall`, `McpTraceColumns`);
  `dashboardId` namespace isolation for multiple trace dashboards; Support
  example pre-registered expectations and audit receipt endpoint/CLI;
  opt-in packages `Reactifact.Masking.Sqlite`, `Reactifact.A2A.AspNetCore` and
  `Reactifact.Knowledge.Cli`.

## Design differences

- **Explicit typing instead of runtime reflection over annotations.** C# has no
  `Annotated[T, Unscoped()]` or `get_type_hints`; wiring is explicit via ports
  and method signatures/attributes. `Reactifact.Generators` provides
  compile-time binding for `[Node]` methods with reflection fallback.
- **Records and explicit validators instead of Pydantic.** Serialization uses
  `System.Text.Json`; canonical JSON profiles differ from Python, so context
  hashes are deterministic within .NET but not byte-identical across languages.
  The default .NET canonicalization tag is `reactifact-canonical-v1` (not
  Python's `canonical-json-v1`), with a named canonicalizer registry for old
  receipts.
- **Join guards live on `Flow.Join`.** .NET has no `CorrelatedConsume`/
  `JoinConsume` classes; duplicate-type rejection, `JoinDuplicatePolicy`
  (`Error`/`LatestBy`/`FromSelector`), `AmbiguousJoinError` and replay
  verification apply to `Flow.Join` and the runtime. Fail-loud node errors use
  .NET's `NodeExecutionException` wrapper, with `AmbiguousJoinError` as the
  inner exception; under `IsolateErrors` they are recorded as isolated node
  errors.
- **Type ids default to full CLR names** (`Namespace.Type`), with
  `[ArtifactType("...")]` for stable contracts. Persistent restoration requires
  registering types via `ArtifactTypes.Register<T>()`.
- **Single-writer commit ordering.** Nodes can run concurrently
  (`MaxConcurrency`) while commits apply sequentially in stable work order.
- **Separate knowledge packages.** Core has no AI/database dependency; optional
  packages add providers, stores, ASP.NET Core, MCP, masking, logging, knowledge
  and cloud connectors. Python uses optional extras on one package.
- **Qdrant parity includes retry and TLS details:** `QdrantIndex` retries HTTP
  408/429/5xx and transport failures with exponential backoff + jitter, honors
  `Retry-After`, exposes `verify`/`caCertificatePath` TLS options, implements
  `IAsyncDisposable`, and reports `SourceException.StatusCode`; malformed
  collection metadata falls back to unknown dimensions like upstream.
- **Chroma support targets the HTTP v1 API** (rather than embedding the Python
  `chromadb` client); GCS/Azure connectors use their REST APIs with bearer/SAS/
  SharedKey auth; S3 uses AWSSDK.S3.
- **PDF extraction is a dependency-free parser** for common content streams;
  complex encodings, OCR and encrypted PDFs are not supported (Python uses
  optional `pypdf`).
- **Confluence children inclusion is a typed enum**
  (`ConfluenceChildrenMode.Never/Always/Auto`) instead of `bool | "auto"`.

## Known gaps / limitations

- The Python repository's E2B adapter is policy-only (no E2B SDK/adapter is
  bundled there either); `Reactifact.Sandbox` ships fake and Docker/Podman
  backends plus the `E2BSandboxPolicy` placeholder. Repository examples cover
  the full ported set including the small quickstart/approval/chat/policy
  examples.
- Some advanced Python eval features and an E2B sandbox adapter (absent in the
  Python package too) are not implemented; image/speech/transcription/video,
  A2A, token/cost accounting, quota and LLM-judge metrics are available.
- `chat_mcp` uses `MapMcp` as a stateless JSON-RPC POST endpoint (no MCP
  streamable-HTTP session manager/SSE server); `McpServer` still supports
  stdio and custom HTTP transports.
- `MedicLab` uses deterministic local fixtures/hypotheses: live web pages via
  `MEDIC_LAB_URLS`, LLM-generated hypotheses/deepening queries/report synthesis
  and cross-claim contradiction links are not yet ported. `Repair` remains
  deterministic for catalog/plan design options (no LLM design/plan/image
  preview/scenario fixtures yet).
- CLI/tooling parity is partial: `new`, `daemon`, `doctor`, `check`, `config`,
  `eval`, `graph`, `replay`, `validate`, `branch`, `dev`, `demo` and
  `traces prune` are Python-only; .NET has `run`, `contracts`, `traces`,
  `scenario`, `skills`, `knowledge`, plus `dotnet new` templates for agent/web
  (no daemon/fastapi_chat templates). The `from-crewai`/`from-langchain` skills
  are represented by the combined `reactifact-migration` skill.
- No Python-byte-identical canonical JSON hashing; cross-language persisted
  contexts are not directly interchangeable.
- HTTP adapters rely on the host for auth/CORS/rate limiting/OpenAPI; SSE is
  one-way without built-in resume.
- PostgreSQL normalized spans/HITL ledger and knowledge job scheduler in multi-
  node HA mode are not built in (single process `--cron`/refresher + ledger
  dedupe are provided).
