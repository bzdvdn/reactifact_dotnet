# AOT и trimming

Reactifact пока не полностью готов к NativeAOT/trimming. В ядре остаются
участки с reflection, безопасные для обычного JIT-приложения, но требующие
внимания при AOT-публикации:

- `NodeMethodBinder` — reflection-fallback для `[Node]`-методов, которые не
  смог понизить source generator (private nested types, generic methods/types,
  неподдерживаемые return-формы и т.п.). Поддерживаемые сигнатуры биндятся
  `Reactifact.Generators` без reflection на каждый вызов. Для каждого fallback
  генератор выдаёт `REACTIFACT001` (Warning).
- `JsonDefaults` по умолчанию использует `DefaultJsonTypeInfoResolver`. AOT-приложения
  могут добавить source-generated `JsonSerializerContext`-метаданные в начало
  цепочки через `JsonDefaults.AddTypeInfoResolver(MyContext.Default)` на старте
  и явно зарегистрировать каждый тип payload через `[JsonSerializable]`.
- `ArtifactTypes` — глобальный реестр типов, заполняемый через `IdOf<T>()` и
  `ArtifactTypes.Register<T>()`. Перед восстановлением snapshot в
  trimmed/AOT-процессе зарегистрируйте все типы payload.

Минимальный smoke-пример находится в `examples/Reactifact.AotSmoke`: он
использует source-generated `[Node]` binder, source-generated
`JsonSerializerContext` и round-trip `ContextSerializer`; CI публикует его с
`-r linux-x64` и запускает нативный бинарник. Перед заявлением
AOT-поддержки для host-приложения опубликуйте минимальный flow с
`PublishAot=true`, зарегистрируйте все типы артефактов и прогоните flow плюс
один round-trip snapshot. До этого считайте WebAssembly/AOT trimming
экспериментальным, а для production используйте обычную .NET 10 публикацию.
