# Security and reliability

## Guardrails

Guardrails inspect or rewrite typed payloads before they enter the context:

- `GuardrailPolicy` evaluates ordered guardrails and returns `Allow`, `Flag`,
  `Redact` or `Block` with a reason; `GuardrailViolation` is thrown in block
  mode.
- Built-ins include pattern/PII checks, injection/deny-list checks and payload
  size limits; custom guardrails implement `IGuardrail`.
- `RuntimeResources.Guardrails` / `RunConfig` wiring enforces guardrails at
  runtime; examples ship `ProductionChangeGuardrail` and
  `SecretRedactionGuardrail`.
- The DevOps example exposes `onViolation: GuardrailAction.Block|Flag` and a
  `safety` demo mode.

## Authorization

- `Principal`, `PermissionPolicy` (capabilities × targets), and `Access` are
  resolved from `RuntimeResources` for each run.
- `IAuthorizer` / `PermissionPolicy.Authorize(principal, action, resource)`
  decide access. `Access.Can(action, resource)` is injectable into nodes;
  `ToolLoop`/tool execution checks tool permissions before running tools.
- The DevOps example denies `admin2` the `ansible` agent before any tools run.

## Prompt masking (`Reactifact.Masking`)

`MaskingLLM` wraps an `ILLMProvider` and masks sensitive values before requests
leave the process:

- Detectors: `RegexDetector` (email, SSN, IBAN, bearer, API keys) and
  `DictionaryDetector` with word normalization/aliases and in-memory storage;
  the separate `Reactifact.Masking.Sqlite` package adds the SQLite-backed
  `SqliteDictionaryDetector` (persistent dictionaries, opt-in dependency).
- `MaskingPolicy` chooses `Allow`/`Mask`/`Block` by kind and message role.
- Deterministic `PlaceholderCodec`/`MaskVault` (HMAC, per-request vault)
  produces stable opaque placeholders such as `[[EMAIL:...]]`, preserving
  model reasoning while restoring values in responses and stream deltas.
- Streaming support via `StreamUnmasker`; JSON-aware restore; fail-closed
  `MaskBlockedException`/`MaskLimitExceededException`; `MaskEvent` telemetry.

## Trace redaction

`IRedactor` (for example `RegexRedactor` with email/SSN/IBAN/bearer/API-key
patterns) is applied to recorded trace text only, never to live context data.
Configure via `RuntimeResources.Redactor`. ASP.NET adapters apply
`RegexRedactor` by default when no redactor is configured (`RedactTraces`).

## HTTP defaults

When ASP.NET Core authorization services are registered, `MapReactifact`,
`MapReactifactChat`, `MapReactifactDashboard`, trace/contract pages,
`MapOnlineEval`, `MapKnowledge` and `MapA2A` require authorization
automatically. Set `RequireAuthorization = false` (or `requireAuthorization:
false` on `MapReactifactTracePages`/`MapReactifactContractsPage`) to explicitly
allow anonymous access. If authorization services are absent and the requirement
is left unset, mapping logs a `Reactifact.AspNetCore.Security` warning so
accidental anonymous exposure is visible; `StarterApp` is an explicit local-demo
opt-out and logs the same warning. The dashboard responses send
`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
`Referrer-Policy: no-referrer`, `Cache-Control: no-store` and a per-response
nonce-based `Content-Security-Policy` (`script-src`/`style-src` allow only
same-origin nonce-tagged resources; Mermaid is served locally from
`/traces/assets/mermaid.min.js`; no CDN and no inline event handlers; style
attributes are limited through `style-src-attr`), and its JSON mutation
endpoints accept at most 256 KiB (HTTP 413). A2A also enforces `MaxRequestBodyBytes` (default 1 MiB, HTTP
413) and `MaxTasks` retention. Error responses hide exception details by default
(`ExposeErrorDetails = false`).

## Context concurrency and patch cost

`Context` is single-writer and not thread-safe. `Application.RunAsync(context, ...)`
takes a run lease and rejects a second concurrent run over the same instance
(`InvalidOperationException`); use `Context.Clone()`/`Branch()` for isolated
parallel runs. Patch application (`ApplyPatch`/`ApplyPatches`) is transactional
and copy-on-write: only touched artifacts, version lists, relations and events
are staged in a private overlay and flushed on success, so a single-artifact
update costs O(touched) instead of copying the whole context. Failed patches and
failed batches leave no partial state; `Clone`/`Branch`/`Merge`/`At` and
serialization remain O(context size) by design. See
[ADR 0002](../adr/0002-transactional-context-mutations.md).

## Session concurrency

`InMemorySessionStore`, `FileSessionStore`, `SqliteSessionStore` and
`PostgresSessionStore` implement the async-first `IAsyncSessionStore` and
`IAsyncConcurrentSessionStore` contracts (`Chat` and HTTP adapters use async
loads/saves/deletes and offload legacy sync-only custom stores with `Task.Run`).
The same stores implement `IConcurrentSessionStore`: `Chat` loads a revision and
saves with compare-and-set, reporting a conflict instead of silently overwriting
another writer's turn. File/SQLite lock per session rather than through one
process-wide mutex; SQLite uses WAL + `busy_timeout`. PostgreSQL also takes a
transaction-scoped advisory lock per session. File/SQLite/InMemory still cannot
lock a whole LLM turn across multiple app instances, so business-level retries
are recommended for multi-instance deployments.

## Streaming and media downloads

`POST /stream` uses a bounded `DropOldest` progress channel
(`ReactifactApiOptions.StreamBufferCapacity`, default 256) and `X-Accel-Buffering: no`,
so slow SSE consumers cannot grow memory without bound; the terminal result/error
is delivered separately. `ToolLoop.RunEventsAsync` applies bounded backpressure and
bounded producer shutdown on early consumer disposal. Image/video providers validate
provider-returned content URLs through `OutboundHttpGuard`, download without
attaching API keys/auth headers, enforce response byte limits, and default to pooled
or guarded HTTP clients instead of creating a new `HttpClient` per provider.
`Chat`/`/chat` report `error_code: turn_failed` and HTTP 500 for failed non-stream
turns instead of masking failures as HTTP 200 fallback replies.

## External URLs

`WebSource` accepts only absolute `http`/`https` URLs, blocks user-info,
loopback, private/link-local/metadata IP ranges, disables automatic redirects
and re-validates every redirect hop. The default HTTP client resolves and pins
validated addresses during connection.

## Stress and concurrency checks

`dotnet test --filter Category=Stress` runs the bounded stress suite: parallel
runs on a shared application, parallel chat sessions and same-session turns,
first-save races across InMemory/File/SQLite stores, retention under concurrent
trace writes and concurrent HTTP `/run` requests.

## Session and trace ownership

- Stores implementing `ISessionOwnerStore` (`InMemory`, `File`, `Sqlite`,
  `Postgres`) persist the session owner. `Chat` checks the resolved owner on
  every turn/history/delete operation and claims ownership on first owned save.
- HTTP adapters resolve the owner from `HttpContext.User` by default
  (`NameIdentifier` / `sub` / `oid` / `Name`) or a custom `OwnerResolver`.
  Chat endpoints return `403` on owner mismatch and `Chat` throws
  `SessionAccessDeniedException`.
- Runs carry `ResourceContext.OwnerId` into `RunTrace.OwnerId`. Trace dashboard
  endpoints filter reads/mutations to traces owned by the current principal;
  unowned legacy traces are hidden by default (`ReactifactDashboardOptions.AllowUnownedTraces = false`
  in the optional `Reactifact.AspNetCore.Dashboard` package).
- Legacy unowned sessions remain claimable by the first owner that saves them.

## Multi-instance chat locking and limits

- `ISessionLockProvider` serializes a whole session turn across instances.
  `PostgresSessionStore` uses a dedicated connection with a session-level
  advisory lock; `FileSessionStore` and `SqliteSessionStore` use a sidecar turn
  lock file. `ChatConfig.LockProvider` / `ReactifactChatOptions.LockProvider`
  allow a custom implementation.
- `SessionConcurrencyException` maps to HTTP `409 Conflict` for JSON chat
  endpoints and an SSE `error` event (`session_conflict`) for streams.
- Outbound HTTP connectors and vector indexes (`HttpConnector`, GitLab,
  Confluence, Qdrant, Chroma, `WebSource`) validate URLs through
  `OutboundHttpGuard` / `OutboundHttpPolicy`; Chroma opts into local networks by
  default for local infrastructure, while other clients default to strict policy.
- Runtime, node, LLM and tool calls emit metrics via `ReactifactTelemetry.Meter`
  (`System.Diagnostics.Metrics`).
- `SqliteTraceStore` supports `maxTraces` retention; `PostgresTraceStore` has
  the equivalent `maxTraces` option.
- `ITraceQueryStore` (`TraceQuery`/`TracePage`) provides store-side filtered and
  paginated trace queries; `InMemoryTraceStore`, `SqliteTraceStore` and
  `PostgresTraceStore` implement it, and the trace dashboard uses owner-pushed
  queries when available.

## Operational limits

- HTTP adapters reject request bodies larger than `MaxRequestBodyBytes`
  (default 1 MiB; set `0` to disable) with HTTP 413.
- `InMemoryTraceStore` supports a retention limit (`maxTraces`); the ASP.NET
  adapter uses a bounded default store (`MaxInMemoryTraces`, default 1000).
- Context provenance lookups and stale-dependency resolution use lazy indexes
  for source relations and commit readers.

## Outbox and idempotency

External side effects are recorded as `PendingAction` state and dispatched after
commit:

- `NodeOutput.Outbox` / `ctx.Outbox` create idempotent actions keyed by
  `idempotencyKey` (`action:{key}` id).
- `IOutboxDispatcher` receives committed actions; `OutboxRetryPolicy` controls
  `MaxAttempts`, `InitialDelay` and `BackoffMultiplier`; `OnDispatchError`
  observes exhausted actions. `Application.FlushPendingActionsAsync` drains
  committed actions on startup or from an application-owned timer without
  running nodes. `Reactifact.Hosting` also provides an optional
  `AddReactifactOutboxWorker(store, ...)` hosted relay that periodically scans
  sessions, takes per-session locks when supported, flushes pending actions and
  saves with optimistic concurrency (Failed statuses are persisted too).
  Delivery is at-least-once: dispatchers must be idempotent on
  `PendingAction.IdempotencyKey`.
- `ActionStatus` (`Pending`, `Dispatched`, `Failed`), `Attempts`, `Error` and
  typed payload are stored on the artifact. `Context.RetryAction(id)` resets a
  failed action.

## Budgets, cancellation and error isolation

- `Budget.Validate()` and `RunConfig.Validate()` reject negative limits,
  non-finite costs, invalid concurrency/iteration counts and negative trace
  save timeouts at application/run boundaries before work starts.
- `Budget { MaxRuns, MaxIterations, MaxDuration, MaxTokens, MaxCost }` stops
  runaway loops with explicit outcomes (`BudgetRunsExceeded`,
  `BudgetTimeExceeded`, `IterationsExhausted`, `BudgetTokensExceeded`,
  `BudgetCostExceeded`, `QuotaExceeded`); CLI returns exit code 3 for
  non-completed runs. Token/cost limits are observed after the in-flight model
  call finishes, and `MaxCost` without a `Pricer` is inert with a warning.
- `Quota` + `QuotaTracker` enforce per-key (principal/tenant) cross-turn limits
  on tokens, cost and calls over an optional rolling `Window`, backed by
  `IQuotaStore`/`InMemoryQuotaStore`; violations raise
  `QuotaExceededException`. Runtime checks quota at turn start, `ToolLoop` and
  `AccountedLLMProvider` record usage.
- `CancellationToken` flows through nodes, tools, providers, knowledge
  ingestion and job runners. Job ledgers support cooperative cancellation via
  `CancelAsync` and polling.
- `IsolateErrors` captures failures in spans and continues; fail-loud cancels
  neighbour nodes through a linked token and raises `NodeExecutionException`.
- `ToolLoop` bounds iterations/tool calls, enforces `Budget`/`Pricer`/`QuotaKey`
  accounting (`ToolLoopStatus.BudgetExceeded` with token/cost/time/tool source)
  and `ToolPolicy` restricts tools per round; `ObservationStore` compacts long
  observations.

## MCP

`Reactifact.Mcp` includes an HTTP/SSE/stdio MCP client (`McpClient`) with tool
wrappers (`prefix=`, destructive annotations), resource/prompt helpers, session
handling and an MCP server exposing tools and `Context` artifacts as
`context://artifacts/{type}` / `context://artifact/{id}` resources.

## Operational notes

- Do not log secrets; Reactifact logging intentionally excludes prompts, tool
  arguments and artifact payloads. Use redaction for traces.
- HTTP host authentication, TLS, CORS and rate limiting are deployment
  responsibilities.
- Classic approval legacy `AgentChat.WithTools` denies synchronously rather
  than pausing; prefer `ToolLoop`/`AddToolAgent` HITL with `PendingQuestion`.
