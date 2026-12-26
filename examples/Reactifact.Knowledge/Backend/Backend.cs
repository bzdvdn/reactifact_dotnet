using Reactifact.Knowledge;

namespace Reactifact.KnowledgeExample;

/// <summary>Shared knowledge backend for the demo: pipeline, docstore and lazy source.</summary>
public sealed class KnowledgeBackend
{
    private KnowledgeBackend(KnowledgePipeline pipeline, IDocStore docstore, LazyKnowledgeSource source,
        string docsDir, string skillsDir, IJobLedger ledger)
    {
        Pipeline = pipeline;
        DocStore = docstore;
        Source = source;
        DocsDir = docsDir;
        SkillsDir = skillsDir;
        Ledger = ledger;
    }

    /// <summary>Ingestion pipeline.</summary>
    public KnowledgePipeline Pipeline { get; }
    /// <summary>Incremental docstore.</summary>
    public IDocStore DocStore { get; }
    /// <summary>Lazy source exposed to the assistant.</summary>
    public LazyKnowledgeSource Source { get; }
    /// <summary>Corpus directory.</summary>
    public string DocsDir { get; }
    /// <summary>Skills directory.</summary>
    public string SkillsDir { get; }
    /// <summary>SQLite job ledger displayed by the /knowledge status page.</summary>
    public IJobLedger Ledger { get; }

    /// <summary>Ensures incremental ingestion has run.</summary>
    public ValueTask EnsureReadyAsync(CancellationToken cancellationToken = default) =>
        Source.EnsureReadyAsync(cancellationToken);

    /// <summary>Builds the default offline/deterministic backend.</summary>
    public static KnowledgeBackend Build(
        string? docs = null,
        string? dataDir = null,
        IKnowledgeEmbedder? embedder = null,
        string? skills = null)
    {
        var docsDir = Path.GetFullPath(docs ?? DefaultDocsDir());
        var data = Path.GetFullPath(dataDir ?? Path.Combine(Directory.GetCurrentDirectory(), ".knowledge"));
        Directory.CreateDirectory(data);
        var pipeline = new KnowledgePipeline(
            new FilesystemConnector(docsDir, sourceId: "knowledge"),
            embedder ?? new HashEmbedder(256),
            chunker: new SectionsChunker(400, 60),
            index: new SqliteIndex(Path.Combine(data, "knowledge.db")),
            archive: new SqliteDocumentArchive(Path.Combine(data, "archive.db")));
        var store = new SqliteDocStore(Path.Combine(data, "state.sqlite3"));
        var source = new LazyKnowledgeSource(pipeline, store);
        var skillsDir = Path.GetFullPath(skills ?? DefaultSkillsDir());
        var ledger = new SqliteJobLedger(Path.Combine(data, "jobs.sqlite3"));
        return new KnowledgeBackend(pipeline, store, source, docsDir, skillsDir, ledger);
    }

    /// <summary>Default corpus directory (copied next to the example or found in the source tree).</summary>
    public static string DefaultDocsDir()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "knowledge-docs");
        if (Directory.Exists(local))
        {
            return local;
        }
        var source = Path.Combine(Directory.GetCurrentDirectory(), "examples", "Reactifact.Knowledge", "docs");
        return Directory.Exists(source) ? source : local;
    }

    /// <summary>Default skills directory.</summary>
    public static string DefaultSkillsDir()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "knowledge-skills");
        if (Directory.Exists(local))
        {
            return local;
        }
        var source = Path.Combine(Directory.GetCurrentDirectory(), "examples", "Reactifact.Knowledge", "skills");
        return Directory.Exists(source) ? source : local;
    }
}
