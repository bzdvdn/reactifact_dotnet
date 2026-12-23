namespace Reactifact;

/// <summary>One long-term memory entry persisted as a key/value JSON document.</summary>
public sealed record MemoryRecord
{
    /// <summary>Namespace the record belongs to.</summary>
    public string Namespace { get; init; } = "";

    /// <summary>Caller-visible key within the namespace.</summary>
    public string Key { get; init; } = "";

    /// <summary>Structured value (for example an artifact pointer).</summary>
    public Dictionary<string, object?> Value { get; init; } = new();

    /// <summary>Searchable text.</summary>
    public string Text { get; init; } = "";

    /// <summary>String tags used for filtering.</summary>
    public Dictionary<string, string> Tags { get; init; } = new();

    /// <summary>Arbitrary JSON-safe metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();

    /// <summary>Record kind (default <c>fact</c>; summaries use <c>summary</c>).</summary>
    public string Kind { get; init; } = "fact";

    /// <summary>Source session id for provenance and erasure.</summary>
    public string SourceSession { get; init; } = "";

    /// <summary>Source artifact id, when derived from an artifact.</summary>
    public string SourceArtifact { get; init; } = "";

    /// <summary>Source artifact version, when known.</summary>
    public int? SourceVersion { get; init; }

    /// <summary>Creation timestamp.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Last update timestamp.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Optional expiry timestamp.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
