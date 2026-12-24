namespace Reactifact.Knowledge;

/// <summary>One document that could not be extracted or indexed.</summary>
public sealed record IngestFailure
{
    /// <summary>Document URI.</summary>
    public string Uri { get; init; } = "";
    /// <summary>Pipeline stage that failed.</summary>
    public string Stage { get; init; } = "";
    /// <summary>Error message.</summary>
    public string Error { get; init; } = "";
    /// <summary>Failed source capture when pipeline capture is enabled.</summary>
    public SourceCapture? Capture { get; init; }
}
