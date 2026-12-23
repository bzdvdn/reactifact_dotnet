# Агенты и AI

AI-возможности живут в `Reactifact.AI` и намеренно не зависят от ядра.
Пакет включает собственную абстракцию провайдера, tool loop, генерацию схем,
structured output и resilient-обёртки; опциональный `Reactifact.AI.Microsoft`
адаптирует `Microsoft.Extensions.AI`.

## Провайдеры

`ILLMProvider` предоставляет генерацию текста и стриминг. Встроенные
реализации:

- `OpenAICompatibleLLMProvider` — OpenAI, OpenRouter, DeepSeek, Groq, Mistral,
  Together, Fireworks, Cerebras, Ollama-совместимые и кастомные эндпоинты;
  поддерживает tool calls, нативный JSON/structured output и SSE-стриминг.
- `AnthropicLLMProvider`, `GeminiLLMProvider`, `OllamaLLMProvider`.
- `TracingLLMProvider` / `WithTracing()` — пишет LLM-вызовы в активную трассу
  (сообщения, ответ, reasoning, tool calls, токены).
- `FakeLLMProvider` — детерминированные сценарные ответы для тестов/примеров.
- `ResilientLLMProvider` / `ResilientEmbedder` — timeout, повторы с
  экспоненциальным backoff для 429/5xx/сетевых ошибок и pacing
  (`min_interval`).

`LLMTool` описывает вызываемый инструмент: имя, заголовок, описание, JSON-
схему, ключевые слова, флаги destructive/mutating/requires-approval и async
handler. `LLMToolCatalog` поддерживает отложенные группы инструментов и
встроенные search/invoke.

## Декларативная конфигурация: `LLMSpec` и `EmbeddingSpec`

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
var description = spec.Describe(); // без секретов
```

- `LLMSpec.FromEnvironment()` читает `REACTIFACT_LLM_*`; `DetectEnvironment()`
  проверяет `OPENROUTER_*`, `OPENAI_*` и `AI_*`; `FromMapping` принимает алиасы
  (`model_name`, `api_token`, `timeout_seconds`) из секции `Reactifact:AI`.
- `Build` возвращает `null` с причиной при ожидаемой ошибке конфигурации;
  `BuildRequired()` бросает `ProviderConfigException`.
- `EmbeddingSpec` устроен аналогично и создаёт `OpenAICompatibleEmbedder` для
  `/embeddings` (или можно передать свой `IEmbedder`).
- `DotEnv.Load()` читает `.env` вверх от текущего/каталога приложения, не
  перезаписывая существующие переменные.
- `ExtraBody`, `ExtraHeaders`, `AuthHeader`/`AuthScheme`/`RawKey`,
  `AllowAnonymous`, `Temperature`/`MaxTokens` позволяют подключать
  совместимые шлюзы.

## Tool calling: `ToolLoop` и `AddToolAgent`

`ToolLoop` выполняет цикл провайдер → tool calls → результаты → финальный
ответ:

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

Возможности:

- Типизированные события через `ToolLoop.RunEventsAsync`: начало/конец раунда,
  tool-call дельты/готовность/запуск/результат, текстовые/ reasoning дельты,
  сворачивание наблюдений, финальный ответ.
- `ToolPolicy` / `DefaultToolPolicy` выбирают/фильтруют инструменты по
  раундам; `ToolSelector` даёт динамический набор.
- `ObservationStore` + `ObservationStoreCompactor` ограничивают длинные
  выводы инструментов (`MaxObservationChars`, `KeepRecentObservations`) и
  дают read-инструмент для свёрнутых наблюдений.
- `IToolApprovalGate` перехватывает `RequiresApproval`/`Destructive`
  инструменты и возвращает `Approved`, `Denied` или `Pending` (`ResumeAsync`).
- Есть native reasoning, structured output (`StructuredLLM`), шаблоны
  промптов (`PromptTemplate`), `AddLLMStep`, `ToolLoopBudgetSource`.

### Flow-рецепт `AddToolAgent`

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

`AddToolAgent` монтирует tool-агента как узел flow. Запросы уточнения или
одобрения превращаются в артефакты `PendingQuestion` (`QuestionKind.Clarify` /
`QuestionKind.Approval`); после ответа в чате цикл возобновляется на следующем
запуске. DevOps-пример использует это для clarify и approval рестарта.

## Атрибут `[Tool]` и генерация схем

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

`LLMTools.FromFunction` оборачивает делегаты; параметры `CancellationToken` не
попадают в JSON-схему. Схемы поддерживают примитивы, enum, коллекции, вложенные
объекты и nullable.

## Мост Microsoft.Extensions.AI

`Reactifact.AI.Microsoft` содержит legacy-совместимость: адаптеры
`IChatClient`, `AgentTools`, `ToolCatalog`, `AgentChat`, `TracingChatClient`,
`FakeChatClient`, `ReplayChatClient`, `OpenAICompatibleChatClient`. Для нового
кода предпочтителен собственный слой `Reactifact.AI`; мост полезен при
интеграции существующих компонентов Microsoft.Extensions.AI.

## Chat engine

`Chat` (в `Reactifact`) не зависит от транспорта:

- `StreamAsync(message, sessionId)` отдаёт события `session`, `status`, `tool`,
  `message`, `error`; `InvokeAsync` возвращает `ChatTurnResult`; `HistoryAsync`
  и `DeleteSessionAsync` управляют историей.
- Блокировка на сессию не даёт ходам перемешаться. `ChatConfig` задаёт
  хранилище, фабрики seed/reply/data/history/pending-answer, память и fallback.
- `ChatMemory` хранит последние сообщения или сворачивает старые в digest-
  артефакт; `ChatTranscript` нормализует историю для клиента.

HTTP/SSE-экспонирование описано в [Вебе и ASP.NET Core](web-and-aspnet.md).
