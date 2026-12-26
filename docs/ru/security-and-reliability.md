# Безопасность и надёжность

## Guardrails

Guardrails проверяют или переписывают типизированные payload до попадания в
контекст:

- `GuardrailPolicy` применяет guardrails по порядку и возвращает `Allow`,
  `Flag`, `Redact` или `Block` с причиной; в режиме block бросается
  `GuardrailViolation`.
- Встроенные проверки: паттерны/PII, инъекции/deny-list, лимиты размера;
  кастомные реализуют `IGuardrail`.
- `RuntimeResources.Guardrails`/`RunConfig` применяют политику в runtime;
  примеры содержат `ProductionChangeGuardrail` и `SecretRedactionGuardrail`.
- DevOps-пример поддерживает `onViolation: GuardrailAction.Block|Flag` и режим
  `safety`.

## Авторизация

- `Principal`, `PermissionPolicy` (capabilities × targets) и `Access`
  резолвятся из `RuntimeResources` на запуск.
- `IAuthorizer` / `PermissionPolicy.Authorize(principal, action, resource)`
  принимают решение. `Access.Can(action, resource)` внедряется в узлы;
  `ToolLoop`/исполнение инструментов проверяет права до запуска.
- В DevOps-примере `admin2` получает отказ для агента `ansible` до вызова
  инструментов.

## Маскирование промптов (`Reactifact.Masking`)

`MaskingLLM` оборачивает `ILLMProvider` и маскирует чувствительные данные до
отправки запроса:

- Детекторы: `RegexDetector` (email, SSN, IBAN, bearer, API keys) и
  `DictionaryDetector` с нормализацией слов/алиасами и памятью; отдельный
  пакет `Reactifact.Masking.Sqlite` добавляет `SqliteDictionaryDetector`
  (персистентные словари, опциональная зависимость).
- `MaskingPolicy` выбирает `Allow`/`Mask`/`Block` по типу и роли сообщения.
- Детерминированные `PlaceholderCodec`/`MaskVault` (HMAC, vault на запрос)
  создают стабильные плейсхолдеры вида `[[EMAIL:...]]`, сохраняя рассуждения
  модели, и восстанавливают значения в ответах и потоковых дельтах.
- Стриминг через `StreamUnmasker`; JSON-aware восстановление; fail-closed
  `MaskBlockedException`/`MaskLimitExceededException`; телеметрия `MaskEvent`.

## HTTP-настройки по умолчанию

Если в хосте зарегистрированы ASP.NET Core authorization services,
`MapReactifact`, `MapReactifactChat`, `MapReactifactDashboard`, страницы
трасс/контрактов, `MapOnlineEval`, `MapKnowledge` и `MapA2A` автоматически
требуют авторизацию. Явно разрешить анонимный доступ можно через
`RequireAuthorization = false` (или `requireAuthorization: false` в
`MapReactifactTracePages`/`MapReactifactContractsPage`). Если authorization
services не зарегистрированы, а требование не задано явно, маппинг пишет
предупреждение в лог `Reactifact.AspNetCore.Security`, чтобы случайное
анонимное развёртывание было заметно; `StarterApp` — явный локальный
demo-opt-out с тем же предупреждением. Ответы дашборда отправляют
`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`,
`Referrer-Policy: no-referrer`, `Cache-Control: no-store` и
`Content-Security-Policy` с per-response nonce (`script-src`/`style-src`
разрешают только same-origin nonce-ресурсы; Mermaid отдаётся локально из
`/traces/assets/mermaid.min.js`; без CDN и inline-обработчиков; style-атрибуты
ограничены через `style-src-attr`), а JSON-эндпоинты мутаций
принимают не более 256 КиБ (HTTP 413). A2A также ограничивает тело запроса (`MaxRequestBodyBytes`, по
умолчанию 1 МиБ, HTTP 413) и число задач (`MaxTasks`). Детали исключений в
HTTP-ответах по умолчанию скрыты (`ExposeErrorDetails = false`).

## Конкурентность контекста и стоимость патчей

`Context` рассчитан на одного писателя и не потокобезопасен.
`Application.RunAsync(context, ...)` берёт аренду запуска и отклоняет второй
одновременный запуск над тем же экземпляром (`InvalidOperationException`); для
изолированного параллельного исследования используйте `Context.Clone()`/`Branch()`.
Применение патчей (`ApplyPatch`/`ApplyPatches`) транзакционно и работает по
принципу copy-on-write: во внутренний overlay попадают только затронутые
артефакты, списки версий, связи и события, а при успехе они сбрасываются в
контекст. Поэтому обновление одного артефакта стоит O(затронутых), а не
копирование всего контекста. Неудачные патчи и батчи не оставляют частичного
состояния; `Clone`/`Branch`/`Merge`/`At` и сериализация по-прежнему имеют
сложность O(размер контекста). См.
[ADR 0002](../adr/0002-transactional-context-mutations.md).

## Конкурентность сессий

`InMemorySessionStore`, `FileSessionStore`, `SqliteSessionStore` и
`PostgresSessionStore` реализуют async-first контракты `IAsyncSessionStore` и
`IAsyncConcurrentSessionStore` (`Chat` и HTTP-адаптеры используют асинхронные
загрузку/сохранение/удаление, а legacy sync-only кастомные хранилища выносят в
`Task.Run`). Те же stores реализуют `IConcurrentSessionStore`: `Chat` загружает
ревизию и сохраняет через compare-and-set, сообщая о конфликте вместо
молчаливой перезаписи чужого хода. File/SQLite блокируют per-session, а не
одним глобальным mutex; SQLite использует WAL + `busy_timeout`. PostgreSQL
дополнительно берёт transaction-scoped advisory lock на сессию. Для
multi-instance развёртываний всё же рекомендуется retry на уровне приложения.

## Стриминг и медиа-загрузки

`POST /stream` использует ограниченный `DropOldest`-канал прогресса
(`ReactifactApiOptions.StreamBufferCapacity`, по умолчанию 256) и заголовок
`X-Accel-Buffering: no`, поэтому медленный SSE-клиент не может неограниченно
растить память; терминальный результат/ошибка доставляются отдельно.
`ToolLoop.RunEventsAsync` применяет backpressure и ограниченное завершение
producer при раннем закрытии потребителя. Image/video провайдеры валидируют
URL контента из ответа через `OutboundHttpGuard`, скачивают без API-ключей и
auth-заголовков, ограничивают размер ответа и по умолчанию используют общие
или guarded HTTP-клиенты вместо создания нового `HttpClient` на провайдер.
`Chat`/`/chat` возвращают `error_code: turn_failed` и HTTP 500 при ошибке
не-stream хода вместо маскировки под HTTP 200 fallback-ответ.

## Внешние URL

`WebSource` принимает только абсолютные `http`/`https` URL, блокирует
user-info, loopback, private/link-local/metadata диапазоны, отключает
автоматические redirects и перепроверяет каждый redirect hop. Встроенный
HTTP-клиент валидирует и пиннит адреса при подключении.

## Редактирование трасс

`IRedactor` (например `RegexRedactor` с паттернами email/SSN/IBAN/bearer/API-
key) применяется только к записываемому тексту трасс, не к живому контексту.
Настраивается через `RuntimeResources.Redactor`.

## Stress- и concurrency-проверки

`dotnet test --filter Category=Stress` запускает ограниченный stress-набор:
параллельные запуски на общем application, параллельные чат-сессии и ходы
одной сессии, гонки первого сохранения для InMemory/File/SQLite stores,
retention при конкурентной записи трасс и конкурентные HTTP `/run` запросы.

## Владение сессиями и трассами

- Stores, реализующие `ISessionOwnerStore` (`InMemory`, `File`, `Sqlite`,
  `Postgres`), хранят владельца сессии. `Chat` проверяет владельца при каждом
  ходе/чтении/удалении и назначает владельца при первом сохранении.
- HTTP-адаптеры определяют владельца из `HttpContext.User` по умолчанию
  (`NameIdentifier` / `sub` / `oid` / `Name`) или через `OwnerResolver`.
  Чат-эндпоинты возвращают `403` при чужой сессии, а `Chat` бросает
  `SessionAccessDeniedException`.
- Запуски переносят `ResourceContext.OwnerId` в `RunTrace.OwnerId`. Эндпоинты
  дашборда трасс фильтруют чтение и изменения по текущему владельцу; трассы
  без владельца скрыты по умолчанию (`ReactifactDashboardOptions.AllowUnownedTraces = false`
  в опциональном пакете `Reactifact.AspNetCore.Dashboard`).
- Legacy-сессии без владельца может забрать первый владелец, который их сохранит.

## Multi-instance блокировки чата и лимиты

- `ISessionLockProvider` сериализует ход сессии между инстансами.
  `PostgresSessionStore` использует отдельное соединение с session-level
  advisory lock; `FileSessionStore` и `SqliteSessionStore` — sidecar-файл
  `.turn.lock`. `ChatConfig.LockProvider` / `ReactifactChatOptions.LockProvider`
  позволяют передать свою реализацию.
- `SessionConcurrencyException` отображается в HTTP `409 Conflict` для JSON
  чат-эндпоинтов и в SSE `error` (`session_conflict`) для стримов.
- Исходящие HTTP-коннекторы и векторные индексы (`HttpConnector`, GitLab,
  Confluence, Qdrant, Chroma, `WebSource`) проверяют URL через
  `OutboundHttpGuard` / `OutboundHttpPolicy`; Chroma по умолчанию допускает
  локальные сети для локальной инфраструктуры, остальные используют строгий
  policy.
- Runtime, узлы, LLM и tool-вызовы публикуют метрики через
  `ReactifactTelemetry.Meter` (`System.Diagnostics.Metrics`).
- `SqliteTraceStore` поддерживает retention `maxTraces`; у `PostgresTraceStore`
  есть аналогичный `maxTraces`.
- `ITraceQueryStore` (`TraceQuery`/`TracePage`) предоставляет store-side фильтрацию и
  пагинацию трасс; его реализуют `InMemoryTraceStore`, `SqliteTraceStore` и
  `PostgresTraceStore`, а дашборд использует owner-pushed запросы при наличии.

## Эксплуатационные лимиты

- HTTP-адаптеры отклоняют тела запросов больше `MaxRequestBodyBytes`
  (по умолчанию 1 МиБ; `0` отключает проверку) с HTTP 413.
- `InMemoryTraceStore` поддерживает лимит хранения (`maxTraces`); ASP.NET-адаптер
  использует ограниченный store по умолчанию (`MaxInMemoryTraces`, 1000).
- Поиск provenance и зависимостей stale в `Context` использует ленивые индексы
  по source-связям и читателям коммитов.

## Outbox и идемпотентность

Побочные эффекты записываются как состояние `PendingAction` и выполняются
после коммита:

- `NodeOutput.Outbox` / `ctx.Outbox` создают идемпотентные действия с ключом
  `idempotencyKey` (id `action:{key}`).
- `IOutboxDispatcher` получает закоммиченные действия; `OutboxRetryPolicy`
  управляет `MaxAttempts`, `InitialDelay`, `BackoffMultiplier`;
  `OnDispatchError` наблюдает исчерпанные попытки.
  `Application.FlushPendingActionsAsync` дренирует закоммиченные действия на
  старте или по таймеру приложения без запуска узлов. В `Reactifact.Hosting`
  есть опциональный `AddReactifactOutboxWorker(store, ...)` hosted-relay:
  периодически сканирует сессии, берёт per-session lock при поддержке store,
  дренирует pending-действия и сохраняет через optimistic concurrency (статус
  Failed тоже персистится). Доставка at-least-once: диспетчер должен быть
  идемпотентным по `PendingAction.IdempotencyKey`.
- `ActionStatus` (`Pending`, `Dispatched`, `Failed`), `Attempts`, `Error` и
  типизированный payload хранятся в артефакте. `Context.RetryAction(id)`
  сбрасывает проваленное действие.

## Бюджеты, отмена и изоляция ошибок

- `Budget.Validate()` и `RunConfig.Validate()` отклоняют отрицательные лимиты,
  нефинитную стоимость, некорректную конкурентность/итерации и отрицательный
  trace save timeout на границе приложения/запуска до начала работы.
- `Budget { MaxRuns, MaxIterations, MaxDuration, MaxTokens, MaxCost }`
  останавливает зацикливание с явными исходами (`BudgetRunsExceeded`,
  `BudgetTimeExceeded`, `IterationsExhausted`, `BudgetTokensExceeded`,
  `BudgetCostExceeded`, `QuotaExceeded`); CLI возвращает код 3 для
  незавершённых запусков. Лимиты токенов/стоимости проверяются после
  завершения текущего вызова модели, а `MaxCost` без `Pricer` неактивен и
  пишет warning.
- `Quota` + `QuotaTracker` задают межходовые лимиты на ключ (принципал/тенант)
  по токенам, стоимости и числу вызовов за опциональное скользящее `Window`
  поверх `IQuotaStore`/`InMemoryQuotaStore`; нарушения бросают
  `QuotaExceededException`. Runtime проверяет квоту в начале хода, а
  `ToolLoop` и `AccountedLLMProvider` записывают расход.
- `CancellationToken` проходит через узлы, инструменты, провайдеры, knowledge-
  инжест и job runner-ы. Ledger поддерживает кооперативную отмену через
  `CancelAsync` и polling.
- `IsolateErrors` фиксирует ошибки в спанах и продолжает; fail-loud отменяет
  соседние узлы связанным токеном и бросает `NodeExecutionException`.
- `ToolLoop` ограничивает итерации/вызовы инструментов, применяет
  `Budget`/`Pricer`/`QuotaKey` (`ToolLoopStatus.BudgetExceeded` с источником
  токенов/стоимости/времени/вызовов инструментов), а `ToolPolicy` —
  доступные инструменты; `ObservationStore` сворачивает длинные наблюдения.

## MCP

`Reactifact.Mcp` содержит HTTP/SSE/stdio MCP-клиент (`McpClient`) с обёртками
инструментов (`prefix=`, destructive-аннотации), работу с ресурсами/промптами,
сессиями и MCP-сервер, отдающий инструменты и артефакты `Context` как
`context://artifacts/{type}` / `context://artifact/{id}`.

## Эксплуатационные примечания

- Не логируйте секреты; логи Reactifact намеренно исключают промпты, аргументы
  инструментов и payload артефактов. Для трасс используйте redaction.
- TLS, CORS и rate limiting — ответственность деплоя; Reactifact включает
  авторизацию автоматически, если в хосте настроены authorization services.
  Трассы включают payload-превью, поэтому проверяйте настройки redaction.
- Legacy approval `AgentChat.WithTools` отказывает синхронно вместо паузы;
  предпочитайте HITL `ToolLoop`/`AddToolAgent` с `PendingQuestion`.
