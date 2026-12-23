namespace Reactifact.Knowledge;

/// <summary>Cheap listing metadata available before fetching a document body.</summary>
public sealed record DocumentMeta
{
    /// <summary>Stable document URI.</summary>
    public string Uri { get; init; } = "";
    /// <summary>Connector step/source id.</summary>
    public string StepId { get; init; } = "";
    /// <summary>Listing fingerprint (ETag, SHA, version).</summary>
    public string Fingerprint { get; init; } = "";
    /// <summary>Optional MIME content type.</summary>
    public string? ContentType { get; init; }
    /// <summary>Optional source-side update time.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }
}
