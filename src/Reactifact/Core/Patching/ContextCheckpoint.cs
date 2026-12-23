namespace Reactifact;

/// <summary>Read-only view of one commit as a named point in a context's history.</summary>
/// <param name="Id">Commit id.</param>
/// <param name="Version">Context version after the commit.</param>
/// <param name="ParentId">Previous commit id, if any.</param>
/// <param name="CreatedAt">Commit wall-clock timestamp.</param>
/// <param name="Author">Node or author that produced the commit.</param>
/// <param name="Writes">Artifact ids written by the commit.</param>
public sealed record ContextCheckpoint(
    string Id,
    int Version,
    string? ParentId,
    DateTimeOffset CreatedAt,
    string Author,
    IReadOnlyList<string> Writes);
