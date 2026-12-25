# Agents and AI

AI support lives in `Reactifact.AI` and is deliberately independent from the
core runtime. The package includes its own provider abstraction, tool loop,
schema generation, structured output and resilient wrappers; an optional
`Reactifact.AI.Microsoft` bridge adapts `Microsoft.Extensions.AI`.

## Providers

`ILLMProvider` exposes text generation and streaming. Built-in implementations:

- `OpenAICompatibleLLMProvider` — OpenAI, OpenRouter, DeepSeek, Groq, Mistral,
  Together, Fireworks, Cerebras, Ollama-compatible and custom endpoints;
  supports tool calls, native JSON/structured output and SSE streaming.
- `AnthropicLLMProvider`, `GeminiLLMProvider`, `OllamaLLMProvider`.
- `TracingLLMProvider` / `WithTracing()` — records LLM calls into the active
  run trace (messages, response, reasoning, tool calls, token usage).
- `AccountedLLMProvider` — wraps any provider and records token usage, computed
  cost and call counts into `RuntimeResources.UsageTracker`, `Quota` and its own
  `Usage` totals (complete and streaming calls).
- `FakeLLMProvider` — deterministic scripted responses for tests and examples.
- `ResilientLLMProvider` / `ResilientEmbedder` — timeout, retries with
  exponential backoff for 429/5xx/network failures and pacing (`min_interval`).

`LLMTool` describes a callable tool: name, title, description, JSON schema,
keywords, destructive/mutating/requires-approval flags and an async handler.
`LLMToolCatalog` supports deferred tool groups and catalog search/invoke.

## Declarative configuration: `LLMSpec` and `EmbeddingSpec`

```csharp
var spec = new LLMSpec
{
    Provider = "openrouter",
    Model = "deepseek/deepseek-v4-flash",
    ApiKeyEnv = "OPENROUTER_API_KEY",
    MaxTokens = 2048,
    RetryAttempts = 3,
    RetryBackoff = TimeSpan.FromSeconds(0.5),
};

var provider = spec.Build(onError: error => Console.WriteLine($"LLM unavailable: {error.Reason}"));
var description = spec.Describe(); // never includes secrets
```

- `LLMSpec.FromEnvironment()` reads `REACTIFACT_LLM_*`; `DetectEnvironment()`
  checks `OPENROUTER_*`, `OPENAI_*` and `AI_*` conventions; `FromMapping`
  accepts aliases such as `model_name`, `api_token`, `timeout_seconds` from
  `appsettings.json` (`Reactifact:AI` section).
- `Build` returns `null` with a reason for expected misconfiguration;
  `BuildRequired()` throws `ProviderConfigException`.
- `EmbeddingSpec` follows the same pattern and builds `OpenAICompatibleEmbedder`
  for `/embeddings` endpoints (or custom `IEmbedder` implementations).
- `DotEnv.Load()` reads `.env` files upward from the current and application
  directories without overwriting existing environment variables.
- `Temp 0` / `ExtraBody` / `ExtraHeaders` / `AuthHeader`/`AuthScheme`/`RawKey` /
  `AllowAnonymous` let you target compatible gateways.

## Tool calling: `ToolLoop` and `AddToolAgent`

`ToolLoop` runs the provider → tool calls → tool results → final answer cycle:

```csharp
var tools = LLMTools.FromObject(new MyTools());
var loop = new ToolLoop(provider, tools, new ToolLoopOptions
{
    SystemPrompt = "You are a careful assistant.",
    MaxIterations = 4,
    MaxToolCalls = 12,
});

var result = await loop.RunAsync("Restart the deployment in staging");
```

Capabilities:

- Typed lifecycle events via `ToolLoop.RunEventsAsync`: round start/end,
  tool-call deltas/ready/started/result, text/reasoning deltas, observations
  folded and final answer.
- `ToolPolicy` / `DefaultToolPolicy` select or filter tools per round;
  `ToolSelector` allows dynamic tool sets.
- `ObservationStore` + `ObservationStoreCompactor` bound long tool outputs
  (`MaxObservationChars`, `KeepRecentObservations`) and expose a read tool for
  folded observations.
- `IToolApprovalGate` intercepts `RequiresApproval`/`Destructive` tools and can
  return `Approved`, `Denied` or `Pending` (`ResumeAsync`).
- Native reasoning fields, structured output (`StructuredLLM`), prompt
  templates (`PromptTemplate`) and `AddLLMStep` flow recipes are included.
- `ToolLoopBudgetSource` connects runtime budgets to token/tool budgets.
- `ToolLoopOptions` accepts `Budget`, `Pricer` and `QuotaKey` (also forwarded by
  `ToolAgentOptions`). Each response is accounted into a local usage tracker,
  `RuntimeResources.UsageTracker` and `RuntimeResources.Quota`; `ToolLoopResult`
  exposes `PromptTokens`, `CompletionTokens`, `TotalTokens` and `Cost`.

### Pricing, quota and token accounting

Core (`Reactifact`) defines accounting primitives without depending on AI:

```csharp
var quota = new QuotaTracker(new Quota
{
    MaxTokens = 100_000,
    MaxCost = 5.0,
    MaxCalls = 200,
    Window = TimeSpan.FromHours(1),
});
var resources = new RuntimeResources
{
    Principal = new Principal("tenant-a"),
    Pricer = (model, prompt, completion) => (prompt + completion) * 0.000001,
    Quota = quota,
};

var loop = await ToolLoop.RunAsync(
    provider,
    [LLMMessage.User("Investigate the alert")],
    tools,
    new ToolLoopOptions
    {
        Budget = new Budget { MaxTokens = 4_000, MaxCost = 0.05 },
        FinalAnswerOnBudget = ToolLoopFinalAnswerMode.LastText,
    },
    resources: resources);
```

- `Pricer` is `(model, promptTokens, completionTokens) => double`; `Pricing.CostOf`
  applies it and rejects NaN/infinite costs. `UsageTracker` aggregates prompt,
  completion, total tokens, calls and cost.
- `Quota` limits `MaxTokens`, `MaxCost` and `MaxCalls` per key over an optional
  `Window`; `QuotaTracker` checks `Exceeded`/`EnsureWithinQuota`, records usage
  and resets windows. `IQuotaStore`/`InMemoryQuotaStore` hold shared window state
  across processes; violations raise `QuotaExceededException`.
- `Budget` adds `MaxTokens` and `MaxCost` to the existing run/iteration/time
  limits. Runtime exposes per-turn totals on `RunResult` (`PromptTokens`,
  `CompletionTokens`, `TotalTokens`, `Cost`) and outcomes
  `BudgetTokensExceeded`, `BudgetCostExceeded` and `QuotaExceeded` (checked at
  turn start and while a budget is exhausted). A token/cost limit is observed
  after the in-flight model call completes. `MaxCost` without a pricer is inert
  and logs a warning.
- `RuntimeResources` carries `Pricer`, `Quota`, per-turn `Budget` and
  `UsageTracker`; `RuntimeResources.QuotaKey()` uses the principal id (or
  `default`). `AccountedLLMProvider` uses these for provider calls made outside
  `ToolLoop`.

### Flow recipe: `AddToolAgent`

```csharp
var agent = flow.AddToolAgent("k8s", problemPort, LLMTools.FromObject(tools),
    goal: problem => problem.Text,
    options: new ToolAgentOptions
    {
        Provider = provider,
        SystemPrompt = "...",
        Hitl = true,
        MaxAsks = 1,
    });
```

`AddToolAgent` mounts a tool-calling agent as a flow node. Clarification or
approval requests become `PendingQuestion` artifacts (`QuestionKind.Clarify` /
`QuestionKind.Approval`); resolving them in the chat UI resumes the loop on the
next run. The DevOps example uses this for clarify and destructive restart
approval.

## LLM judge

`Reactifact.AI.LLMJudge` turns a provider into an async `OnlineEvalMetric` that
asks for strict JSON (`{"score": ..., "comment": "..."}`) and grades a trace or
context:

```csharp
var correctness = LLMJudge.Correctness(provider);           // reference-based
var relevance = LLMJudge.Relevance(provider, continuous: true); // 0..1 score
var metricResult = await correctness.ScoreAsync(evalInput);

var parsed = LLMJudge.Parse("""{"score": true, "comment": "equivalent"}""");
var custom = LLMJudge.Metric(provider, "Is the answer concise?",
    key: "concise", parse: text => LLMJudge.Parse(text, continuous: true));
```

- Rubrics are exposed as `CorrectnessInstructions`, `RelevanceInstructions` and
  `FaithfulnessInstructions`; `ScoreAsync` handles custom instructions, model,
  temperature, max tokens and `JudgeParser` callbacks, and includes `Inputs`,
  `Outputs` and (for correctness) `ReferenceOutputs` in the prompt.
- `LLMJudge.Parse` tolerates surrounding prose and partial JSON, accepts
  `score`/`value` and `comment`/`reason`, booleans, numbers, continuous scores,
  snapping to explicit `choices`, and true/yes text fallback.
- `OnlineEvalMetric` now supports sync and async constructors with
  `ScoreAsync(input, cancellationToken)`; `OnlineEvaluator` awaits it. The
  legacy `Evaluate` delegate stays for API compatibility and throws when called
  on an async metric.

## Sandboxed tools

`Reactifact.Sandbox` exposes untrusted command execution behind a backend-neutral
`ISandboxBackend`/`ISandbox` boundary (no silent fallback to in-process
execution):

```csharp
var backend = new DockerSandboxBackend(
    runtime: "podman",
    defaultPolicy: new DockerSandboxPolicy { Image = "python:3.12-slim", Timeout = 30 });
var tool = new SandboxTool(backend: backend); // ToLLMTool() for ToolLoop
var result = await tool.ExecuteAsync("python /workspace/task.py");
```

- `SandboxPolicy` limits timeout, network, workdir and output; subclasses add
  Docker constraints (`Image`, `User`, `Memory`, `Cpus`, `PidsLimit`,
  `ReadOnlyRoot`, tmpfs sizes) or E2B template names.
- `FakeSandboxBackend` scripts deterministic responses/files for tests;
  `DockerSandboxBackend` runs hardened one-shot containers via Docker/Podman CLI
  and fails closed (`SandboxUnavailable`) when the runtime is missing.
- `SandboxTool` returns a structured `SandboxToolResult` (nonzero exit codes
  are data, backend failures are errors) and can be wrapped as an `LLMTool`.

## `[Tool]` attribute and schema generation

Mark methods with `[Tool]` and expose an object to `LLMTools.FromObject`:

```csharp
public sealed class K8sTools
{
    [Tool(Name = "kubectl_get", Title = "Get Kubernetes resource",
          Keywords = ["pods", "kubernetes"])]
    public Task<K8sSnapshot> GetAsync(string resource, string @namespace = "default",
        CancellationToken cancellationToken = default) => ...;

    [Tool(Name = "kubectl_restart", Destructive = true, RequiresApproval = true)]
    public Task<RestartResult> RestartAsync(string deployment, string @namespace) => ...;
}
```

`LLMTools.FromFunction` wraps delegates; `CancellationToken` parameters are
excluded from generated JSON schemas. Schemas cover primitives, enums,
collections, nested objects and nullable values.

## Media providers

`Reactifact.AI` includes optional image, text-to-speech and transcription
interfaces with OpenAI-compatible HTTP implementations:

- `IImageProvider` / `OpenAICompatibleImageProvider` — posts JSON to
  `{baseUrl}/images`, decodes `data[0].b64_json` (or fetches a returned `url`),
  supports per-call `size`/`n`/`quality`/`style`/`aspectRatio`/`outputFormat`
  overrides and transient retries.
- `ISpeechProvider` / `OpenAICompatibleSpeechProvider` — posts JSON to
  `{baseUrl}/audio/speech` (model, input, voice, response format, speed,
  instructions, extra params) and returns audio bytes.
- `ITranscriberProvider` / `OpenAICompatibleTranscriber` — multipart upload to
  `{baseUrl}/audio/transcriptions` (file, model, optional language/prompt/format).
- `MediaProviders.ImageFromEnvironment`, `SpeechFromEnvironment` and
  `TranscriberFromEnvironment` build providers from `IMAGE_*`/`SPEECH_*`/
  `TRANSCRIBER_*` (falling back to `OPENROUTER_API_KEY`/`OPENAI_API_KEY`) and
  return null without a key.
- `VideoProvider` (submit → poll → download) is implemented by
  `SoraVideoProvider`, `RunwayVideoProvider`, `LumaVideoProvider` and
  `OpenRouterVideoProvider`; `MediaProviders.VideoFromEnvironment` selects one
  from `VIDEO_PROVIDER` and API keys, and `PollAsync` tolerates transient fetch
  failures.

## MCP server tracing

`McpServer` accepts an optional `McpTraceConfig` (constructor parameter
`tracing`). Every `tools/call` can be recorded as a standalone `RunTrace` with
one `NodeSpan` (`Node = "mcp"`, `Stage = "mcp"`), a `ToolCallSpan` and a typed
`McpToolCall` write reference (`tool`, `arguments`, `resultPreview`,
`isError`, `error`, `durationMs`):

```csharp
var server = new McpServer(tools, tracing: new McpTraceConfig
{
    TraceStore = store, // ITraceStore or IAsyncTraceStore
    ContextFactory = info => new McpTraceContext
    {
        Scope = "mcp:prod:demo",
        SessionId = "mcp:session-1",
        Metadata = new Dictionary<string, string> { ["app_type"] = "demo" },
    },
    RecordArguments = true,
    RecordOutput = true,
    Redactor = new RegexRedactor(),
    MaxDataChars = 4000,
    ClassifyError = result => result is string text && text.StartsWith("error", StringComparison.OrdinalIgnoreCase)
        ? text
        : null,
});
```

Pass host metadata through `HandleRequestAsync(request, requestInfo)` or
`HandleJsonAsync(json, requestInfo)` using `McpRequestInfo` (`Tool`,
`RequestId`, `Transport`, `ProtocolVersion`, `ClientName`, `ClientVersion`,
`SessionId`); non-empty fields and `channel = "mcp"` land on
`RunTrace.Metadata`. `Initialize` captures protocol version and client info
for later calls; `ServeStdioAsync` defaults transport to `stdio`.
`RecordArguments` is off by default; sensitive keys (`token`, `secret`,
`password`, `authorization`, `cookie`, `api_key`, `apikey`) are masked unless
`SensitiveKeys` is emptied; both arguments and output are redacted and bounded.
`ClassifyError` marks application-level error payloads in the trace without
changing the MCP response. Tracing failures are logged and never fail the tool.
`McpTraceColumns.Default()` provides a ready `"MCP tool"` `TraceColumn` for the
typed `McpToolCall` artifact. `TraceStoreProvider` resolves the store per call.

## A2A (Agent2Agent)

`Reactifact.A2A` is the client/tool/remote-node package; the ASP.NET Core
server router is in `Reactifact.A2A.AspNetCore` (namespace `Reactifact.A2A`):

- `A2AClient` fetches the Agent Card (`/.well-known/agent-card.json`), calls
  `message/send`, streams `message/stream` SSE, and queries/cancels tasks.
- `A2AAgentTool` wraps a remote agent as an `LLMTool` (`ToLLMTool`) for
  `ToolLoop`/`AddToolAgent`.
- `A2ARemoteExtensions.AddRemoteAgent<TSource,TOutput>` mounts a remote agent
  as a native Flow node; a remote `input-required` task becomes a local
  `PendingQuestion` carrying task/context/input notes and resumes the same
  remote task after the human answers.
- `A2AEndpointExtensions.MapA2A(application, options)` serves the Agent Card
  and JSON-RPC methods in ASP.NET Core, maps a paused `PendingQuestion` to
  `input-required`, and bounds the in-process task store.

## Microsoft.Extensions.AI bridge

`Reactifact.AI.Microsoft` provides legacy interop: `IChatClient` adapters,
`AgentTools`, `ToolCatalog`, `AgentChat`, `TracingChatClient`,
`FakeChatClient`, `ReplayChatClient` and `OpenAICompatibleChatClient`.
Prefer the own `Reactifact.AI` layer for new code; the bridge is useful when
integrating existing `Microsoft.Extensions.AI` components.

## Chat engine

`Chat` (in `Reactifact`) is transport-neutral:

- `StreamAsync(message, sessionId)` yields `session`, `status`, `tool`,
  `message` and `error` events; `InvokeAsync` returns a `ChatTurnResult`;
  `HistoryAsync` and `DeleteSessionAsync` manage transcripts.
- Per-session locking prevents interleaved turns. `ChatConfig` wires the store,
  seed/reply/data/history factories, pending-answer factory, memory digest and
  fallback reply.
- `ChatMemory` keeps recent messages or summarizes older turns into a digest
  artifact; `ChatTranscript` normalizes history for clients.

See [Web and ASP.NET Core](web-and-aspnet.md) for HTTP/SSE exposure.
