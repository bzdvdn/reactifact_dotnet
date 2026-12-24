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

- Детекторы: `RegexDetector` (email, SSN, IBAN, bearer, API keys),
  `DictionaryDetector` с нормализацией слов/алиасами и памятью/SQLite.
- `MaskingPolicy` выбирает `Allow`/`Mask`/`Block` по типу и роли сообщения.
- Детерминированные `PlaceholderCodec`/`MaskVault` (HMAC, vault на запрос)
  создают стабильные плейсхолдеры вида `[[EMAIL:...]]`, сохраняя рассуждения
  модели, и восстанавливают значения в ответах и потоковых дельтах.
- Стриминг через `StreamUnmasker`; JSON-aware восстановление; fail-closed
  `MaskBlockedException`/`MaskLimitExceededException`; телеметрия `MaskEvent`.

## Редактирование трасс

`IRedactor` (например `RegexRedactor` с паттернами email/SSN/IBAN/bearer/API-
key) применяется только к записываемому тексту трасс, не к живому контексту.
Настраивается через `RuntimeResources.Redactor`.

## Outbox и идемпотентность

Побочные эффекты записываются как состояние `PendingAction` и выполняются
после коммита:

- `NodeOutput.Outbox` / `ctx.Outbox` создают идемпотентные действия с ключом
  `idempotencyKey` (id `action:{key}`).
- `IOutboxDispatcher` получает закоммиченные действия; `OutboxRetryPolicy`
  управляет `MaxAttempts`, `InitialDelay`, `BackoffMultiplier`;
  `OnDispatchError` наблюдает исчерпанные попытки.
- `ActionStatus` (`Pending`, `Dispatched`, `Failed`), `Attempts`, `Error` и
  типизированный payload хранятся в артефакте. `Context.RetryAction(id)`
  сбрасывает проваленное действие.

## Бюджеты, отмена и изоляция ошибок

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
- HTTP-аутентификация, TLS, CORS и rate limiting — ответственность деплоя.
- Legacy approval `AgentChat.WithTools` отказывает синхронно вместо паузы;
  предпочитайте HITL `ToolLoop`/`AddToolAgent` с `PendingQuestion`.
