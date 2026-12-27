# Участие в разработке

Спасибо за улучшение Reactifact для .NET.

## Соглашения репозитория

- **Один публичный тип на файл**, XML-документация на каждом публичном члене
  (CS1591 — ошибка через `GenerateDocumentationFile`).
- Включены `Nullable` и `TreatWarningsAsErrors=true`; встроенные анализаторы
  .NET и `.editorconfig` следят за стилем.
- Ядро `Reactifact` не должно зависеть от AI/БД; интеграции — в отдельных
  пакетах.
- Следуйте стилю: records для доменных payload, `ValueTask`/`Task` для async
  API, `I*` для интерфейсов, `*Extensions` для рецептов flow.
- Примеры — обычные .NET-проекты в `examples/` с README и `appsettings.json`
  (и launch-профилями для web-режимов).

## Проверки качества

Перед pull request выполните:

```bash
dotnet build Reactifact.slnx
dotnet format Reactifact.slnx --verify-no-changes --no-restore
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj
```

Для применения форматирования: `dotnet format Reactifact.slnx --no-restore`.

### Снимок публичного API

Экспортируемая поверхность ядра зафиксирована в
`tests/Reactifact.Tests/PublicApi.approved.txt`. Осознанное изменение API
обновляет снимок:

```bash
UPDATE_PUBLIC_API=1 dotnet test --filter PublicApiTests
```

Проверьте diff, что изменение намеренное и задокументировано.

### Интеграционные тесты PostgreSQL

CI и release-workflow поднимают `pgvector/pgvector:pg16` и выставляют
`REACTIFACT_TEST_POSTGRES`, поэтому pgvector-тесты реально выполняются. Локально
установите переменную, чтобы прогнать тесты персистентности/knowledge PostgreSQL;
без неё они возвращаются сразу:

```bash
REACTIFACT_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Database=postgres" \
  dotnet test --filter "FullyQualifiedName~Postgres"
```

Тестам `PgVectorIndex` также нужно доступное расширение `vector`; иначе они
пропускаются.

## Добавление пакета или примера

1. Создайте `.csproj` со стандартными метаданными (Version, PackageId,
   Description, Authors, License, RepositoryUrl на
   `https://github.com/bzdvdn/reactifact_dotnet`, PackageTags).
2. Добавьте проект в `Reactifact.sln` и `Reactifact.slnx` через `dotnet sln add`.
3. Добавьте тесты в `tests/Reactifact.Tests` и ссылку из тестового проекта.
4. Опишите пакет/пример в `README.md`, `docs/en/` и `docs/ru/`.
5. Проверьте, что `dotnet pack Reactifact.slnx -c Release` проходит
   (source-generator пакет содержит только анализатор; остальные включают README).

GitHub Actions workflow `release` (вручную или по тегу `v*`) выполняет
build/format/tests с PostgreSQL/pgvector, пакует все пакеты и tool `reactifact`
в `artifacts/` и публикует в NuGet при заданном секрете `NUGET_API_KEY`.

## Стиль коммитов

Используйте conventional-префиксы (`feat`, `fix`, `docs`, `test`, `refactor`,
`chore`) и логичные этапы с зелёными build/format/тестами.

## Лицензия

Отправляя вклад, вы соглашаетесь с лицензией MIT.

## Coverage and benchmarks

CI enforces Cobertura coverage thresholds with `python3 scripts/check_coverage.py
TestResults --min-line 75 --min-branch 60` and runs a smoke pass of
`benchmarks/Reactifact.Benchmarks`. Run them locally after changes:

```bash
dotnet test tests/Reactifact.Tests/Reactifact.Tests.csproj --collect:"XPlat Code Coverage" --results-directory TestResults
python3 scripts/check_coverage.py TestResults --min-line 75 --min-branch 60 \
  --min-package-line 50 --min-package-branch 35 --postgres-min-line 30 --postgres-min-branch 20 \
  --ratchet scripts/coverage-baseline.json
dotnet run --project benchmarks/Reactifact.Benchmarks -c Release -- --iterations 500
bash scripts/check_packages.sh   # NuGet pack + MapMcp consumer + CLI tool install smoke
```
