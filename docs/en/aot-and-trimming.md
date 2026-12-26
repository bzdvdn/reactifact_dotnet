# AOT and trimming

Reactifact is not yet fully NativeAOT/trimming-ready. The core runtime uses
reflection in a few places that are safe for normal JIT apps but require
attention for AOT publishing:

- `NodeMethodBinder` is the reflection fallback for `[Node]` methods that the
  source generator cannot lower (private nested types, generic methods/containing
  types, unsupported return shapes, etc.). Supported signatures are bound by
  `Reactifact.Generators` without per-call reflection. The generator reports
  `REACTIFACT001` (Warning) for every method that falls back.
- `JsonDefaults` uses `DefaultJsonTypeInfoResolver` by default. AOT apps can
  prepend source-generated `JsonSerializerContext` metadata with
  `JsonDefaults.AddTypeInfoResolver(MyContext.Default)` during startup, and
  register every payload type explicitly with `[JsonSerializable]`.
- `ArtifactTypes` is a process-wide registry populated by `IdOf<T>()` and
  `ArtifactTypes.Register<T>()`. Register every persisted payload type before
  restoring snapshots in a trimmed/AOT process.

A minimal smoke example lives at `examples/Reactifact.AotSmoke`: it uses the
source-generated `[Node]` binder, a source-generated `JsonSerializerContext` and
a `ContextSerializer` snapshot round-trip; CI publishes it with `-r linux-x64`
and runs the native binary. Before claiming AOT support
for a host application, publish a minimal flow with `PublishAot=true`, register
all artifact types and run one flow plus one snapshot round-trip. Until then,
treat WebAssembly/AOT trimming as experimental and prefer regular .NET 10
publishing for production.
