namespace Reactifact;

/// <summary>One committed state transition: a patch plus what it read and wrote.</summary>
/// <param name="Id">Deterministic commit id derived from the transition.</param>
/// <param name="ParentId">Previous commit id, if any.</param>
/// <param name="Version">Monotonic commit sequence number.</param>
/// <param name="Author">Node or author that produced the commit.</param>
/// <param name="Reads">Artifact ids read by the producing node.</param>
/// <param name="Writes">Artifact ids created, updated or deleted by the commit.</param>
/// <param name="Operations">Summary of committed operations.</param>
/// <param name="Timestamp">Wall-clock commit time; excluded from ids and hashes.</param>
public sealed record Commit(
    string Id,
    string? ParentId,
    int Version,
    string Author,
    IReadOnlyList<string> Reads,
    IReadOnlyList<string> Writes,
    IReadOnlyList<CommitOperation> Operations,
    DateTimeOffset Timestamp);
