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
- `AccountedLLMProvider` — оборачивает любой провайдер и учитывает токены,
  вычисленную стоимость и число вызовов в `RuntimeResources.UsageTracker`,
  `Quota` и собственных итогах `Usage` (обычные и streaming-вызовы).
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
- `ToolLoopOptions` принимает `Budget`, `Pricer` и `QuotaKey` (их также
  пробрасывает `ToolAgentOptions`). Каждый ответ учитывается в локальном
  usage tracker, `RuntimeResources.UsageTracker` и `RuntimeResources.Quota`;
  `ToolLoopResult` отдаёт `PromptTokens`, `CompletionTokens`, `TotalTokens` и
  `Cost`.

### Цены, квоты и учёт токенов

Ядро (`Reactifact`) определяет примитивы учёта без зависимости от AI:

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

- `Pricer` — `(model, promptTokens, completionTokens) => double`;
  `Pricing.CostOf` применяет его и отклоняет NaN/бесконечную стоимость.
  `UsageTracker` суммирует prompt/completion/total токены, вызовы и стоимость.
- `Quota` ограничивает `MaxTokens`, `MaxCost` и `MaxCalls` на ключ за
  опциональное `Window`; `QuotaTracker` проверяет `Exceeded`/
  `EnsureWithinQuota`, записывает расход и сбрасывает окна. `IQuotaStore`/
  `InMemoryQuotaStore` хранят общее состояние окон между процессами; нарушения
  бросают `QuotaExceededException`.
- `Budget` добавляет `MaxTokens` и `MaxCost` к лимитам запусков/итераций/
  времени. Runtime отдаёт итоги хода в `RunResult` (`PromptTokens`,
  `CompletionTokens`, `TotalTokens`, `Cost`) и исходы `BudgetTokensExceeded`,
  `BudgetCostExceeded`, `QuotaExceeded` (проверяется в начале хода и при
  исчерпании бюджета). Лимит токенов/стоимости наблюдается после завершения
  текущего вызова модели. `MaxCost` без pricer-а неактивен и пишет warning.
- `RuntimeResources` хранит `Pricer`, `Quota`, `Budget` хода и `UsageTracker`;
  `RuntimeResources.QuotaKey()` берёт id принципала (или `default`).
  `AccountedLLMProvider` использует их для вызовов провайдера вне `ToolLoop`.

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

## LLM-судья

`Reactifact.AI.LLMJudge` превращает провайдер в асинхронную `OnlineEvalMetric`,
которая просит строгий JSON (`{"score": ..., "comment": "..."}`) и оценивает
трассу или контекст:

```csharp
var correctness = LLMJudge.Correctness(provider);           // по эталону
var relevance = LLMJudge.Relevance(provider, continuous: true); // 0..1
var metricResult = await correctness.ScoreAsync(evalInput);

var parsed = LLMJudge.Parse("""{"score": true, "comment": "equivalent"}""");
var custom = LLMJudge.Metric(provider, "Is the answer concise?",
    key: "concise", parse: text => LLMJudge.Parse(text, continuous: true));
```

- Рубрики доступны как `CorrectnessInstructions`, `RelevanceInstructions` и
  `FaithfulnessInstructions`; `ScoreAsync` поддерживает свои инструкции, модель,
  temperature, max tokens и callback `JudgeParser`, включает `Inputs`,
  `Outputs` и (для correctness) `ReferenceOutputs` в промпт.
- `LLMJudge.Parse` терпим к тексту вокруг и частичному JSON, принимает
  `score`/`value` и `comment`/`reason`, булевы значения, числа, continuous-
  оценки, привязку к явным `choices` и fallback true/yes в тексте.
- `OnlineEvalMetric` поддерживает sync- и async-конструкторы с
  `ScoreAsync(input, cancellationToken)`; `OnlineEvaluator` его ожидает.
  Устаревший делегат `Evaluate` оставлен для совместимости API и бросает
  исключение при вызове у async-метрики.

## Инструменты в песочнице

`Reactifact.Sandbox` выполняет недоверенные команды через backend-нейтральную
границу `ISandboxBackend`/`ISandbox` (без тихого fallback в сам процесс):

```csharp
var backend = new DockerSandboxBackend(
    runtime: "podman",
    defaultPolicy: new DockerSandboxPolicy { Image = "python:3.12-slim", Timeout = 30 });
var tool = new SandboxTool(backend: backend); // ToLLMTool() для ToolLoop
var result = await tool.ExecuteAsync("python /workspace/task.py");
```

- `SandboxPolicy` ограничивает timeout, сеть, workdir и вывод; наследники
  добавляют Docker-ограничения (`Image`, `User`, `Memory`, `Cpus`, `PidsLimit`,
  `ReadOnlyRoot`, размеры tmpfs) или имя E2B-шаблона.
- `FakeSandboxBackend` детерминированно отвечает для тестов;
  `DockerSandboxBackend` запускает укреплённые одноразовые контейнеры через
  Docker/Podman CLI и fail-closed (`SandboxUnavailable`) без runtime.
- `SandboxTool` возвращает структурный `SandboxToolResult` (ненулевой exit code
  — данные, ошибки бэкенда — исключения) и оборачивается в `LLMTool`.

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

## Медиа-провайдеры

В `Reactifact.AI` есть опциональные интерфейсы изображений, синтеза речи и
транскрипции с OpenAI-совместимыми HTTP-реализациями:

- `IImageProvider` / `OpenAICompatibleImageProvider` — JSON в
  `{baseUrl}/images`, декодирование `data[0].b64_json` (или скачивание `url`),
  переопределения `size`/`n`/`quality`/`style`/`aspectRatio`/`outputFormat`,
  повторы при временных ошибках.
- `ISpeechProvider` / `OpenAICompatibleSpeechProvider` — JSON в
  `{baseUrl}/audio/speech` (model, input, voice, формат, speed, instructions и
  extra params) → аудио-байты.
- `ITranscriberProvider` / `OpenAICompatibleTranscriber` — multipart-загрузка в
  `{baseUrl}/audio/transcriptions` (file, model, language/prompt/format).
- `MediaProviders.ImageFromEnvironment`, `SpeechFromEnvironment` и
  `TranscriberFromEnvironment` собирают провайдеры из `IMAGE_*`/`SPEECH_*`/
  `TRANSCRIBER_*` (fallback на `OPENROUTER_API_KEY`/`OPENAI_API_KEY`) и
  возвращают null без ключа.
- `VideoProvider` (submit → poll → download) реализован
  `SoraVideoProvider`, `RunwayVideoProvider`, `LumaVideoProvider` и
  `OpenRouterVideoProvider`; `MediaProviders.VideoFromEnvironment` выбирает
  провайдера по `VIDEO_PROVIDER` и ключам, а `PollAsync` переживает временные
  ошибки fetch.

## Трассировка MCP-сервера

`McpServer` принимает опциональный `McpTraceConfig` (параметр конструктора
`tracing`). Каждый `tools/call` может записываться как отдельный `RunTrace` с
одним `NodeSpan` (`Node = "mcp"`, `Stage = "mcp"`), `ToolCallSpan` и
типизированной write-ссылкой `McpToolCall` (`tool`, `arguments`,
`resultPreview`, `isError`, `error`, `durationMs`):

```csharp
var server = new McpServer(tools, tracing: new McpTraceConfig
{
    TraceStore = store, // ITraceStore или IAsyncTraceStore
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

Передавайте метаданные хоста через `HandleRequestAsync(request, requestInfo)` или
`HandleJsonAsync(json, requestInfo)` с помощью `McpRequestInfo` (`Tool`,
`RequestId`, `Transport`, `ProtocolVersion`, `ClientName`, `ClientVersion`,
`SessionId`); непустые поля и `channel = "mcp"` попадают в
`RunTrace.Metadata`. `Initialize` запоминает версию протокола и client info
для последующих вызовов; `ServeStdioAsync` по умолчанию ставит transport
`stdio`. `RecordArguments` по умолчанию выключен; чувствительные ключи
(`token`, `secret`, `password`, `authorization`, `cookie`, `api_key`,
`apikey`) маскируются, если не очистить `SensitiveKeys`; аргументы и вывод
редактируются и ограничиваются по длине. `ClassifyError` помечает
application-level ошибки в трассе, не меняя MCP-ответ. Ошибки трассировки
логируются и никогда не ломают tool. `McpTraceColumns.Default()` даёт готовую
колонку `"MCP tool"` (`TraceColumn`) для типизированного артефакта
`McpToolCall`. `TraceStoreProvider` разрешает хранилище на каждый вызов.

## A2A (Agent2Agent)

`Reactifact.A2A` — клиентский пакет (клиент/инструмент/remote-узел); ASP.NET Core
серверный роутер вынесен в `Reactifact.A2A.AspNetCore` (namespace `Reactifact.A2A`):

- `A2AClient` получает Agent Card (`/.well-known/agent-card.json`), вызывает
  `message/send`, стримит `message/stream` (SSE), запрашивает/отменяет задачи.
- `A2AAgentTool` оборачивает удалённого агента в `LLMTool` (`ToLLMTool`) для
  `ToolLoop`/`AddToolAgent`.
- `A2ARemoteExtensions.AddRemoteAgent<TSource,TOutput>` монтирует удалённого
  агента как узел Flow; `input-required` становится локальным `PendingQuestion`
  с task/context/input notes и продолжает ту же удалённую задачу после ответа.
- `A2AEndpointExtensions.MapA2A(application, options)` поднимает Agent Card и
  JSON-RPC методы в ASP.NET Core, отображает паузу `PendingQuestion` в
  `input-required` и ограничивает in-process хранилище задач.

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
