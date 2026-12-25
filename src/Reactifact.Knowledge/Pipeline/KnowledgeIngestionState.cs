namespace Reactifact.Knowledge;

/// <summary>Mutable per-run counters, document maps and failure list for an ingestion pass.</summary>
internal sealed class KnowledgeIngestionState
{
    public KnowledgeIngestionState(string sourceId, IDocStore? store, string signature)
    {
        SourceId = sourceId;
        Store = store;
        Signature = signature;
    }

    public string SourceId { get; }
    public IDocStore? Store { get; }
    public string Signature { get; }
    public int Documents { get; set; }
    public int Indexed { get; set; }
    public int Changed { get; set; }
    public int Skipped { get; set; }
    public int Deleted { get; set; }
    public int Failed { get; set; }
    public double DurationMs { get; set; }
    public List<IngestFailure> Failures { get; } = [];
    public Dictionary<string, string> Current { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocEntry> Entries { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentMeta> Metas { get; set; } = new(StringComparer.Ordinal);
    public HashSet<string> Wanted { get; set; } = new(StringComparer.Ordinal);
    public IReadOnlyList<RawDocument> Artifacts { get; set; } = [];

    public IngestReport ToReport(int cacheHits, int cacheMisses) => new()
    {
        SourceId = SourceId,
        DocumentsIngested = Documents,
        ChunksIndexed = Indexed,
        DocumentsChanged = Changed,
        DocumentsSkipped = Skipped,
        DocumentsDeleted = Deleted,
        DocumentsFailed = Failed,
        Failures = Failures.ToArray(),
        DurationMs = DurationMs,
        EmbedCacheHits = cacheHits,
        EmbedCacheMisses = cacheMisses,
    };
}
