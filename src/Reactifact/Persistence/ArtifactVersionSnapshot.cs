using System.Text.Json;

namespace Reactifact;

/// <summary>Serializable snapshot of one artifact revision in the history.</summary>
public sealed record ArtifactVersionSnapshot
{
    /// <summary>Artifact id.</summary>
    public string ArtifactId { get; init; } = "";

    /// <summary>Artifact version.</summary>
    public int Version { get; init; }

    /// <summary>Stable type id of the payload.</summary>
    public string Type { get; init; } = "";

    /// <summary>Serialized payload at this version.</summary>
    public JsonElement Data { get; init; }

    /// <summary>Canonical content hash of the payload.</summary>
    public string ContentHash { get; init; } = "";

    /// <summary>Commit that created this revision, or null for seed versions.</summary>
    public string? CommitId { get; init; }

    /// <summary>Creation time of this revision.</summary>
    public DateTimeOffset? CreatedAt { get; init; }
}
