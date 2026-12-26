---
name: reactifact-rag
description: Retrieve external content in Reactifact for .NET — configure Sources (FileSystemSource, CsvSource, WebSource, IndexSource), register them on RuntimeResources, fan out with AddSearchSources, materialize documents with AddMaterializeDoc, resolve citations and compose RAG/reactive recipes. Use when a C#/.NET flow must search files, spreadsheets or the web, cite sources, ground answers in documents or use SkillLibrary instructions. For corpus ingestion and indexes use reactifact-knowledge; for model/tool loops use reactifact-llm.
---

# Retrieval, sources and RAG in Reactifact .NET

Retrieval is a **source capability**, not agent logic. `ISource` knows how to
`SearchAsync(query, limit, ct)` and `ResolveAsync(reference, ct)`; steps consume
`SourceRef` artifacts and keep citations in provenance.

## Sources

`Reactifact` core includes `FileSystemSource`, `CsvSource`, `WebSource`;
`Reactifact.Knowledge` adds `IndexSource` over a `KnowledgePipeline`.
`Knowledge.Sqlite`/`Postgres`/Qdrant/Chroma provide persistent indexes.

```csharp
var resources = new RuntimeResources();
resources.RegisterSource(new FileSystemSource("./docs", sourceId: "docs",
    extensions: [".md", ".txt"]));
resources.RegisterSource(new CsvSource("./data", sourceId: "tables"));
resources.RegisterSource(new WebSource(["https://example.com/guide"], sourceId: "web"));
```

`WebSource` and knowledge connectors use `OutboundHttpGuard` by default:
public HTTP(S) only, DNS pinning at connect time, no auto-redirects, private
networks blocked unless an explicit `OutboundHttpPolicy.AllowLocal` is passed.

## Fan-out and materialize recipes

```csharp
using Reactifact;

public sealed record Question(string Text);
public sealed record Doc(string Text, string Locator, string Title);
public sealed record Answer(string Text, IReadOnlyList<string> Sources);

var flow = new Flow("rag");
var question = flow.Input<Question>();
var refs = flow.AddSearchSources(question,
    query: artifact => artifact.Data.Text,
    limit: 5,
    name: "search");
var docs = flow.AddMaterializeDoc<Doc>(
    refs,
    docFactory: (_, refArtifact, content) => new Doc(
        content?.ToString() ?? "",
        refArtifact.Data.Locator,
        refArtifact.Data.Title),
    name: "resolve");
var answer = flow.Node<Answer>("answer", RSteps.Answer,
    Inputs.Of(("question", question.Readonly()), ("docs", docs.Debounce().Many())));
flow.Output(answer);

public static class RSteps
{
    [Node]
    public static NodeOutput<Answer> Answer(
        Artifact<Question> question,
        IReadOnlyList<Artifact<Doc>> docs)
    {
        if (docs.Count == 0)
        {
            return new Answer("Nothing found in the sources.", []);
        }
        var sources = docs.Select(d => d.Data.Locator)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var text = string.Join("\n\n", docs.Take(3).Select(d => d.Data.Text.Trim()));
        return NodeOutput.Create(
            new Answer(text, sources),
            links: docs.Select(d => new ProvenanceLink(Relations.SupportedBy, d.Id)).ToArray());
    }
}
```

`SourceSearch.SearchAsync(resources, query, ownerId, limit)` fans out over all
registered sources and ranks by score; `SourceRef.StableId()` yields a stable
id across runs. `SourceSearch` also honors `owner`/query scoping (`QueryId`) for
multi-turn flows. For structured tabular data use `CsvSource` returning
`SourceTable`, materialize a typed `Spreadsheet` artifact and compute
arithmetic in deterministic C# — not in the model.

## Query-time retrieval over a knowledge index

`IndexSource` wraps a `KnowledgePipeline` and can be registered as a normal
source (`new IndexSource(pipeline, sourceId: "knowledge", hybrid: true,
maxPerDocument: 1)`). See `Reactifact.Knowledge` example's `LazyKnowledgeSource`
for lazy incremental ingestion before first search. `WebSource` also supports
`ResolveCapturedAsync` and `CaptureIdentity` when raw capture receipts are needed.

## Runtime skills vs agent skills

`SkillLibrary.Load(directory)` in core reads certain Markdown files with
`name`/`description` frontmatter and returns matching `Skill(Name, Description,
Body)` instructions for the current situation (e.g., "how to format a report");
prepend `skill.Body` to the prompt when `skills.Match(situation)` matches. This
is **runtime** skill injection, distinct from coding-agent `SKILL.md` files
installed by `reactifact skills install` (which guide you while writing the app).

## Recipes and pitfalls

- Use `SkillLibrary`/`MemoryStore` for instruction and long-term memory; use
  `AddMaterializeDoc` rather than reading files imperatively inside steps.
- Ground answers with `ProvenanceLink(Relations.SupportedBy/ExtractedFrom, ...)`
  so `Context.Why`/`Sources` and audit receipts expose citations.
- Keep retrieval deterministic when possible (keyword/hash embedders in tests);
  stub `ISource` or use `InMemoryConnector`/`FakeLLMProvider` in tests.
- Do not bypass `OutboundHttpGuard` for user-supplied URLs; keep redirects off.
- `WebSource`/connectors are sources, not a full crawler; for maintained
  corpora, ingestion belongs in `reactifact-knowledge`.
