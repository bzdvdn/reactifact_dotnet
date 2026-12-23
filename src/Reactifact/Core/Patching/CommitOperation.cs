namespace Reactifact;

/// <summary>Summary of one committed operation, kept in the commit log.</summary>
/// <param name="Kind">Operation kind: create, refresh, update, delete, link or unlink.</param>
/// <param name="ArtifactId">Id of the affected artifact.</param>
/// <param name="TypeId">Stable type id of the payload, for data operations.</param>
/// <param name="ContentHash">Content hash of the payload, for data operations.</param>
/// <param name="Relation">Relation name, for link operations.</param>
/// <param name="TargetId">Target artifact id, for link operations.</param>
public sealed record CommitOperation(
    string Kind,
    string ArtifactId,
    string? TypeId = null,
    string? ContentHash = null,
    string? Relation = null,
    string? TargetId = null);
