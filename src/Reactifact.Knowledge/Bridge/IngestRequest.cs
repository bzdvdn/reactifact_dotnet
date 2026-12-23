namespace Reactifact.Knowledge;

/// <summary>Serializable request to run one knowledge ingestion pass from a flow step.</summary>
public sealed record IngestRequest
{
    /// <summary>Skip unchanged documents when true.</summary>
    public bool Incremental { get; init; }
    /// <summary>Optional doc-store path.</summary>
    public string? StatePath { get; init; }
    /// <summary>How per-document failures are handled.</summary>
    public DocumentErrorMode OnError { get; init; } = DocumentErrorMode.FailFast;
    /// <summary>Optional batch size.</summary>
    public int? BatchSize { get; init; }
}
