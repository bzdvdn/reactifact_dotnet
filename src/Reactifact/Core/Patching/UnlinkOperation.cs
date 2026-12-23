namespace Reactifact;

/// <summary>Removes provenance edges matching the given source and optional filters.</summary>
/// <param name="SourceId">Source artifact id.</param>
/// <param name="Relation">Relation to remove, or null for any relation.</param>
/// <param name="TargetId">Target to remove, or null for any target.</param>
public sealed record UnlinkOperation(string SourceId, string? Relation, string? TargetId)
    : PatchOperation;
