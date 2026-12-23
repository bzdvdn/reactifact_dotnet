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
