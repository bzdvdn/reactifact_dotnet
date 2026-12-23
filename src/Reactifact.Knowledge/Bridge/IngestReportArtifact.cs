namespace Reactifact.Knowledge;

/// <summary>Flow-compatible artifact payload summarizing one ingestion run.</summary>
public sealed record IngestReportArtifact
{
    /// <summary>Source id.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Documents seen.</summary>
    public int DocumentsIngested { get; init; }
    /// <summary>Chunks indexed.</summary>
    public int ChunksIndexed { get; init; }
    /// <summary>Run duration in milliseconds.</summary>
    public double DurationMs { get; init; }
    /// <summary>Documents changed.</summary>
    public int DocumentsChanged { get; init; }
    /// <summary>Documents skipped as unchanged.</summary>
    public int DocumentsSkipped { get; init; }
    /// <summary>Documents deleted by reconciliation.</summary>
    public int DocumentsDeleted { get; init; }
    /// <summary>Documents that failed.</summary>
    public int DocumentsFailed { get; init; }
    /// <summary>Per-document failures.</summary>
    public IReadOnlyList<IngestFailure> Failures { get; init; } = [];
    /// <summary>Embedding cache hits.</summary>
    public int EmbedCacheHits { get; init; }
    /// <summary>Embedding cache misses.</summary>
    public int EmbedCacheMisses { get; init; }
    /// <summary>Run status.</summary>
    public IngestStatus Status { get; init; }
    /// <summary>Fatal error, when any.</summary>
    public string? Error { get; init; }

    /// <summary>Builds a report artifact from a pipeline report.</summary>
    public static IngestReportArtifact FromReport(string sourceId, IngestReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new IngestReportArtifact
        {
            SourceId = string.IsNullOrEmpty(sourceId) ? report.SourceId : sourceId,
            DocumentsIngested = report.DocumentsIngested,
            ChunksIndexed = report.ChunksIndexed,
            DurationMs = report.DurationMs,
            DocumentsChanged = report.DocumentsChanged,
            DocumentsSkipped = report.DocumentsSkipped,
            DocumentsDeleted = report.DocumentsDeleted,
            DocumentsFailed = report.DocumentsFailed,
            Failures = report.Failures,
            EmbedCacheHits = report.EmbedCacheHits,
            EmbedCacheMisses = report.EmbedCacheMisses,
            Status = report.Status,
            Error = report.Error,
        };
    }
}
