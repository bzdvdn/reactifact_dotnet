---
name: reactifact-llm
description: Add and shape LLM nodes in Reactifact for .NET — configure ILLMProvider via LLMSpec/DotEnv, structured output into typed artifacts, ToolLoop and AddToolAgent HITL, [Tool] schema generation, prompts as raw strings, token/cost budgets, quota and pricing, resilience, and FakeLLMProvider tests. Use when a flow needs a model call, tool calling, structured JSON, system prompts, retries, approval gates or cost limits, or when an LLM node fails or overspends. Not for RAG (reactifact-rag) or knowledge ingestion (reactifact-knowledge).
---

# LLM nodes in Reactifact.AI

The LLM is a **resource**, not the framework. `Reactifact` core stays AI-free;
`Reactifact.AI` provides `ILLMProvider`, providers, tool loops and accounting.
`Reactifact.AI.Microsoft` is an optional bridge to `Microsoft.Extensions.AI`
(`IChatClient`); inject either behind a `[FromService]`/DI resource.

## Provider configuration

```csharp
using Reactifact;
using Reactifact.AI;

DotEnv.Load();
var spec = LLMSpec.FromEnvironment()
    ?? LLMSpec.DetectEnvironment();
var provider = spec?.Build(onError: error => Console.WriteLine($"LLM unavailable: {error.Reason}"));
```

`ILLMProvider` supports `CompleteAsync` and `StreamAsync`. Built-in providers:
`OpenAICompatibleLLMProvider` (OpenAI/OpenRouter/DeepSeek/Groq/Mistral/
Ollama-compatible/custom endpoints), `AnthropicLLMProvider`,
`GeminiLLMProvider`, `OllamaLLMProvider`, `TracingLLMProvider` (`WithTracing()`),
`AccountedLLMProvider`, `FakeLLMProvider`, and `ResilientLLMProvider`
(timeout/retry/backoff/pacing). `LLMSpec.FromMapping(...)` reads the
`Reactifact:AI` `appsettings.json` section; `LLMSpec` never logs secrets.

Register a provider on `RuntimeResources` (`resources.Register<ILLMProvider>(provider)`)
or ASP.NET Core DI (`services.AddSingleton<ILLMProvider>(provider)` and
`AddReactifact`). In a `[Node]` step inject `[FromService] ILLMProvider? provider`
or use `RuntimeResources` when the provider is optional.

## Structured output into typed artifacts

```csharp
public sealed record AnswerBody(string Text);

[Node]
public static async Task<AnswerBody> StructuredAnswer(
    Artifact<Question> question,
    [FromService] ILLMProvider provider,
    CancellationToken cancellationToken)
{
    var body = await StructuredLLM.CompleteAsync<AnswerBody>(
        provider,
        new LLMRequest
        {
            SystemPrompt = """
                Answer the user's question in one short sentence.
                """,
            Messages = [LLMMessage.User(question.Data.Text)],
            MaxOutputTokens = 512,
        },
        maxAttempts: 2,
        cancellationToken: cancellationToken);
    return body;
}
```

`StructuredLLM` sends a JSON schema, retries malformed JSON up to `maxAttempts`
and throws `LLMStructuredOutputException` with `RawText` when it still fails.
Catch `LLMStructuredOutputException`/`LLMProviderException`/`HttpRequestException`
for deterministic offline fallbacks; when no provider is configured, return an
explicit offline answer rather than crashing the flow.

## Tools and `ToolLoop`

```csharp
public sealed class K8sTools(IK8sClient k8s)
{
    [Tool(Name = "kubectl_get", Description = "Read a Kubernetes resource.",
        Group = "k8s", Tags = ["k8s", "read"])]
    public Task<K8sSnapshot> GetAsync(string resource, string @namespace,
        CancellationToken cancellationToken = default) =>
        k8s.GetAsync(resource, @namespace, cancellationToken).AsTask();

    [Tool(Name = "kubectl_restart", Description = "Restart a deployment.",
        Group = "k8s", Destructive = true, RequiresApproval = true, Mutating = true)]
    public Task<RestartResult> RestartAsync(string deployment, string @namespace,
        CancellationToken cancellationToken = default) =>
        k8s.RestartAsync(deployment, @namespace, cancellationToken).AsTask();
}

var tools = LLMTools.FromObject(new K8sTools(k8s));
var result = await ToolLoop.RunAsync(
    provider,
    [LLMMessage.User("Why is the checkout pod crashing?")],
    tools,
    new ToolLoopOptions
    {
        SystemPrompt = "You are a Kubernetes expert. Use tools to investigate.",
        MaxIterations = 4,
        MaxToolCalls = 12,
        Stream = true,
        OnEvent = evt => Console.WriteLine(evt),
    });
```

Use `ToolLoop.RunEventsAsync` for typed lifecycle events (`RoundStartedEvent`,
`ToolCallStartedEvent`, `ToolResultReadyEvent`, `FinalAnswerEvent`, ...).
`IToolPolicy`/`DefaultToolPolicy`/`GuardTool` gate dangerous tools; approval
tools stop with `ToolLoopStatus.WaitingForApproval` and a serializable
`ToolLoopState` (resume with `ResumeAsync` or mount `AddToolAgent` to bridge
`PendingQuestion` through chat). `ToolLoopOptions` supports `MaxObservationChars`,
`KeepRecentObservations`, `FinalAnswerOnBudget`, `ToolSelector`,
`ObservationStore`, `Budget`, `Pricer`, `QuotaKey`.

Preserve tool loops in a Flow with `flow.AddToolAgent`:

```csharp
var agent = flow.AddToolAgent(
    "k8s", k8sPort, LLMTools.FromObject(new K8sTools(k8s)),
    goal: problem => problem.Text,
    options: new ToolAgentOptions
    {
        Provider = provider,
        SystemPrompt = """
            You are a Kubernetes expert. Ask for the namespace when it is missing.
            """,
        Hitl = true,
        MaxAsks = 1,
        MaxIterations = 4,
        MaxToolCalls = 12,
    });
```

## Budgets, pricing and quota

```csharp
var resources = new RuntimeResources
{
    Principal = new Principal("tenant-a"),
    Pricer = (model, prompt, completion) => (prompt + completion) * 0.000001,
    Quota = new QuotaTracker(new Quota
    {
        MaxTokens = 100_000,
        MaxCost = 5.0,
        MaxCalls = 200,
        Window = TimeSpan.FromHours(1),
    }),
};
```

`Budget` supports `MaxRuns`, `MaxIterations`, `MaxDuration`, `MaxTokens`,
`MaxCost`; `RunResult` exposes `PromptTokens`, `CompletionTokens`, `TotalTokens`,
`Cost`. Outcomes include `BudgetTokensExceeded`, `BudgetCostExceeded` and
`QuotaExceeded`. `Pricing.CostOf` validates `Pricer` results; `AccountedLLMProvider`
accounts calls made outside `ToolLoop`.

## Prompt and testing guidance

- Write prompts as raw multiline strings (`"""`) or interpolated raw blocks
  (`$"""..."""`), not `+` concatenation; keep system prompts in a `Prompts/`
  folder or constants next to the step.
- `FakeLLMProvider` (`Enqueue(LLMResponse.Text(...))` or
  `LLMResponse.WithToolCalls(...)`) makes deterministic tests and examples;
  `ReplayChatClient`/`Replay` verify deterministic runs.
- `Reactifact.AI.Microsoft` adapts `IChatClient`/`AIFunction`; prefer the native
  `ILLMProvider`/`LLMTool` contract for budgets, approvals and tracing.
