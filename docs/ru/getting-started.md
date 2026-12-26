# Быстрый старт

## Требования

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) — в `global.json`
  закреплена версия `10.0.116` с `rollForward: latestFeature`.
- Опционально: PostgreSQL 14+ для `Reactifact.Postgres` (и
  `Reactifact.Knowledge.Postgres` с расширением `pgvector` для
  `PgVectorIndex`), а также ключи провайдеров для живых
  LLM-вызовов.

## Сборка и тесты

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
```

Репозиторий — единый solution: пакеты в `src/`, запускаемые примеры в
`examples/`, тесты в `tests/`.

## Первый flow

Начните с шаблона:

```bash
dotnet new install Reactifact.Templates
dotnet new reactifact-agent -n MyAgent
dotnet run --project MyAgent
# веб-чат + дашборд:
dotnet new reactifact-web -n MyWebAgent
dotnet run --project MyWebAgent
```

Или опишите канонический типизированный `[Node]`-flow вручную (подключите
пакеты `Reactifact` и `Reactifact.Generators`):

```csharp
using Reactifact;

var flow = new Flow("qa");
var question = flow.Input<Question>();
var answer = flow.Node<Answer>("answer", Steps.BuildAnswer, Inputs.Of(("question", question)));
flow.Output(answer);

var app = flow.BuildApplication(new RunConfig { Traces = true });
var result = await app.RunAsync(new Question("hello"));

Console.WriteLine(result.Require<Answer>().Data.Text); // HELLO
Console.WriteLine(result.Outcome);                      // Completed
Console.WriteLine(result.Hash);                         // sha256 состояния

public sealed record Question(string Text);
public sealed record Answer(string Text);

public static class Steps
{
    [Node]
    public static Linked<Answer> BuildAnswer(Question question) =>
        new(new Answer(question.Text.ToUpperInvariant()), id: "answer:main");
}
```

`Flow.BuildApplication()` компилирует статический граф и возвращает
`Application`. `Application.RunAsync` принимает seed, `Context` или `Budget` и
поддерживает ресурсы, хранилище трасс, сервисы, outbox-диспетчер и
`ResourcesFactory` на запуск. API async-first: предпочитайте `*Async`-методы
для запусков, чата, session/trace/key-value/checkpoint-хранилищ и
`ContextSerializer.SaveFileAsync`/`LoadFileAsync`; синхронные члены
(`Application.Run`, `Scenario.Run`, `Chat.Invoke`, sync-методы хранилищ) —
удобные обёртки для скриптов и тестов. Legacy sync-only кастомные хранилища
выносятся в `Task.Run` async-адаптерами и не блокируют потоки запросов.

В ASP.NET Core хосте `Reactifact.Hosting` подключает приложение к штатным
`IServiceCollection`/`IConfiguration`:

```csharp
builder.Services.AddReactifact(options =>
{
    options.Flow = flow;
    options.RunConfig = new RunConfig { Traces = true };
});
// [FromService]-параметры [Node]-методов резолвятся из IServiceProvider хоста.
// Опциональный hosted outbox relay: builder.Services.AddReactifactOutboxWorker(store);
var reactifact = app.Services.GetRequiredService<Application>();
app.MapReactifactChat(reactifact, new ReactifactChatOptions { /* seed/reply hooks */ });
```

## Канонические узлы

Канонический стиль — типизированный метод `[Node]`, который понижает
`Reactifact.Generators` (reflection binder — fallback). Параметры внедряются из
типизированных входов и специальных коллабораторов; `NodeContext<TOut>`
остаётся низкоуровневым escape hatch для динамических/generic-узлов и
inline-лямбд:

```csharp
public sealed record Report(string Text);
public sealed record AuditEntry(string SourceId);

public static class Steps
{
    [Node]
    public static Linked<Report> Build(
        Artifact<Question> question,
        Changes changes,
        Progress progress,
        IReadOnlyContext context)
    {
        progress.Report("Готовлю отчёт…");
        changes.Create(new AuditEntry(question.Id), $"audit:{question.Id}");
        return new Linked<Report>(new Report(question.Data.Text), $"report:{question.Id}");
    }
}
```

Поддерживаются: типизированные и «сырые» входы, `NodeContext`,
`NodeContext<TOut>`, `IReadOnlyContext`, `ArtifactEvent`, `RuntimeResources`,
`Progress`, `IProgress<string>`, `Changes`, `Human<TOut>`, `Outbox`,
`CancellationToken`, сервисы из хоста/`RuntimeResources`, параметры с
`[FromInput]` / `[FromService]`. Возвращать можно `T`, `T?` (`null` — no-op),
`NodeOutput<T>`, `Linked<T>`, `Updated<T>`, `Task`/`ValueTask`-варианты или
`NodeOutput` из интерактивных helper-ов.

## Конфигурация

- **AI-провайдеры:** `LLMSpec.FromEnvironment()`, `LLMSpec.DetectEnvironment()`,
  `LLMSpec.FromMapping`, `EmbeddingSpec`, `DotEnv.Load()`.
- **Веб-хосты:** читают `Reactifact:AI` и `Reactifact:Logging` из
  `appsettings.json` и переменные окружения `REACTIFACT_LOG_*`.
- **Примеры:** у каждого есть `appsettings.json`; опциональные секреты описаны
  в `.env.example`. Скопируйте в `.env` (файл в `.gitignore`).

Пример `.env`:

```dotenv
OPENROUTER_API_KEY=...
OPENROUTER_MODEL=deepseek/deepseek-v4-flash
```

## Запуск примеров

```bash
# детерминированное демо ядра
dotnet run --project examples/Reactifact.Demo

# веб-чат support на :5080
dotnet run --project examples/Reactifact.Support -- web

# DevOps-агент в браузере на :5081
dotnet run --project examples/Reactifact.DevOps -- web

# knowledge-ассистент на :5082
dotnet run --project examples/Reactifact.Knowledge -- web

# мультиформатный knowledge ingest + журнал задач
dotnet run --project examples/Reactifact.KnowledgeFormats

# два приложения (research + ops) с общим trace-хранилищем на :5083
dotnet run --project examples/Reactifact.Workspaces -- web

# ревью diff, исследование с ветвлением и демо outbox/masking
dotnet run --project examples/Reactifact.CodeReview -- --demo
dotnet run --project examples/Reactifact.ForkLab
dotnet run --project examples/Reactifact.Outbox
dotnet run --project examples/Reactifact.Masking

# рецепты и оставшиеся примеры: crew, tour, лаборатория гипотез и ремонт
dotnet run --project examples/Reactifact.Crew
dotnet run --project examples/Reactifact.Tour
dotnet run --project examples/Reactifact.MedicLab
dotnet run --project examples/Reactifact.Repair
```

Подробности по режимам, эндпоинтам и настройкам — в [Примерах](examples.md).

## CLI

Проект `Reactifact.Cli` упаковывается как .NET tool с командой `reactifact`.
Из репозитория его можно запускать через `dotnet run`:

```bash
dotnet run --project src/Reactifact.Cli -- version
dotnet run --project src/Reactifact.Cli -- run \
  --assembly examples/Reactifact.Demo/bin/Debug/net10.0/Reactifact.Demo.dll \
  --type Reactifact.Demo.DemoPipeline --member BuildApp --seed '{"Text":"..."}'
```

Все команды — в [Справочнике CLI](cli.md).

## Что дальше

- [Базовые концепции](core-concepts.md)
- [Агенты и AI](agents-and-ai.md)
- [Knowledge и RAG](knowledge.md)
- [Веб и ASP.NET Core](web-and-aspnet.md)
