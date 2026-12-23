using System.Text.Json;

namespace Reactifact;

/// <summary>Serializable snapshot of one active or deleted artifact.</summary>
public sealed record ArtifactSnapshot
{
    /// <summary>Artifact id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Stable type id of the payload.</summary>
    public string Type { get; init; } = "";

    /// <summary>Serialized payload.</summary>
    public JsonElement Data { get; init; }

    /// <summary>Artifact version.</summary>
    public int Version { get; init; }

    /// <summary>Canonical content hash of the payload.</summary>
    public string ContentHash { get; init; } = "";

    /// <summary>Creation time of this version.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Author that produced this version, if known.</summary>
    public string? ProducedBy { get; init; }
}
