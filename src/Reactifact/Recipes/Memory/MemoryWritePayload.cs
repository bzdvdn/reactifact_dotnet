namespace Reactifact;

/// <summary>Outbox payload for a deferred post-commit memory write.</summary>
public sealed record MemoryWritePayload
{
    /// <summary>Memory key within the store namespace.</summary>
    public string Key { get; init; } = "";

    /// <summary>Searchable text.</summary>
    public string Text { get; init; } = "";

    /// <summary>Record kind.</summary>
    public string Kind { get; init; } = "summary";

    /// <summary>String tags.</summary>
    public Dictionary<string, string> Tags { get; init; } = new();

    /// <summary>Optional TTL in seconds.</summary>
    public double? TtlSeconds { get; init; }

    /// <summary>Source session id.</summary>
    public string SourceSession { get; init; } = "";

    /// <summary>Source artifact id.</summary>
    public string SourceArtifact { get; init; } = "";

    /// <summary>Source artifact version.</summary>
    public int? SourceVersion { get; init; }

    /// <summary>Source artifact type id.</summary>
    public string DataType { get; init; } = "";
}
