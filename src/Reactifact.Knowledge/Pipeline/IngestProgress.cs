namespace Reactifact.Knowledge;

/// <summary>A progress event emitted by <see cref="KnowledgePipeline.RunAsync"/>.</summary>
public sealed record IngestProgress
{
    /// <summary>Source id.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Stage name (start, fetch, extract, embed, index, reconcile, done, document, failed).</summary>
    public string Stage { get; init; } = "";
    /// <summary>Document URI, when applicable.</summary>
    public string? Uri { get; init; }
    /// <summary>Documents seen so far.</summary>
    public int Documents { get; init; }
    /// <summary>Chunks seen so far.</summary>
    public int Chunks { get; init; }
    /// <summary>Documents failed so far.</summary>
    public int Failed { get; init; }
}
