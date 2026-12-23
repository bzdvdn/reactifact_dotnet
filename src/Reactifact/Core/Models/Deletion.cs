namespace Reactifact;

/// <summary>Content-free marker recording an ordinary artifact deletion.</summary>
/// <param name="ArtifactId">Id of the deleted artifact.</param>
/// <param name="ArtifactType">Stable type id of the deleted payload.</param>
/// <param name="Version">Version that was deleted.</param>
/// <param name="ContentHash">Content hash of the deleted payload.</param>
/// <param name="Reason">Optional human-readable reason.</param>
[ArtifactType("reactifact.deletion")]
public sealed record Deletion(
    string ArtifactId,
    string ArtifactType,
    int Version,
    string ContentHash,
    string Reason = "");
