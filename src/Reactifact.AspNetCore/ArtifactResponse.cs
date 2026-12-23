using System.Text.Json;

namespace Reactifact.AspNetCore;

/// <summary>Serialized view of one active artifact returned by the HTTP API.</summary>
public sealed record ArtifactResponse
{
    /// <summary>Artifact id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Stable type id of the payload.</summary>
    public string Type { get; init; } = "";

    /// <summary>Artifact version.</summary>
    public int Version { get; init; }

    /// <summary>Canonical content hash of the payload.</summary>
    public string Sha256 { get; init; } = "";

    /// <summary>Serialized payload.</summary>
    public JsonElement Data { get; init; }
}
