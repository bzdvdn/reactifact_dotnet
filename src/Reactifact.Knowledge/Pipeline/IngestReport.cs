namespace Reactifact.Knowledge;

/// <summary>Summary of one knowledge pipeline run.</summary>
public sealed record IngestReport
{
    /// <summary>Documents seen during the run.</summary>
    public int DocumentsIngested { get; init; }
    /// <summary>Chunks indexed (or produced when no index is configured).</summary>
    public int ChunksIndexed { get; init; }
    /// <summary>Source id.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Duration in milliseconds.</summary>
    public double DurationMs { get; init; }
    /// <summary>Embedding cache hits.</summary>
    public int EmbedCacheHits { get; init; }
    /// <summary>Embedding cache misses.</summary>
    public int EmbedCacheMisses { get; init; }
    /// <summary>Documents changed.</summary>
    public int DocumentsChanged { get; init; }
    /// <summary>Documents skipped as unchanged.</summary>
    public int DocumentsSkipped { get; init; }
    /// <summary>Documents deleted by reconciliation.</summary>
    public int DocumentsDeleted { get; init; }
    /// <summary>Documents that failed.</summary>
    public int DocumentsFailed { get; init; }
    /// <summary>Per-document failures when collecting errors.</summary>
    public IReadOnlyList<IngestFailure> Failures { get; init; } = [];
    /// <summary>Fatal run error, when orchestrators wrap a failed run.</summary>
    public string? Error { get; init; }
    /// <summary>True when the run was skipped by a ledger.</summary>
    public bool Skipped { get; init; }
    /// <summary>Reason for skipping.</summary>
    public string Reason { get; init; } = "";

    /// <summary>Derived run status.</summary>
    public IngestStatus Status
    {
        get
        {
            if (Skipped)
            {
                return IngestStatus.Skipped;
            }
            if (!string.IsNullOrEmpty(Error))
            {
                return IngestStatus.Failed;
            }
            if (DocumentsFailed <= 0)
            {
                return IngestStatus.Ok;
            }
            return DocumentsIngested > DocumentsFailed ? IngestStatus.Partial : IngestStatus.Failed;
        }
    }
}
