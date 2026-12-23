namespace Reactifact.Knowledge;

/// <summary>Outcome of one pipeline run, kept per source for visibility.</summary>
public sealed record RunRecord
{
    /// <summary>ISO timestamp of the run.</summary>
    public string At { get; init; } = "";
    /// <summary>Whether the run completed successfully.</summary>
    public bool Ok { get; init; }
    /// <summary>Error message on failure.</summary>
    public string Error { get; init; } = "";
    /// <summary>Run duration in seconds.</summary>
    public double DurationSeconds { get; init; }
    /// <summary>Documents ingested.</summary>
    public int Documents { get; init; }
    /// <summary>Chunks indexed.</summary>
    public int Chunks { get; init; }
    /// <summary>Documents changed.</summary>
    public int Changed { get; init; }
    /// <summary>Documents skipped because unchanged.</summary>
    public int Skipped { get; init; }
    /// <summary>Documents deleted by reconciliation.</summary>
    public int Deleted { get; init; }
    /// <summary>Embedding cache hits.</summary>
    public int EmbedCacheHits { get; init; }
    /// <summary>Embedding cache misses.</summary>
    public int EmbedCacheMisses { get; init; }
}
