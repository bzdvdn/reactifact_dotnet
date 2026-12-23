namespace Reactifact;

/// <summary>Adds a provenance edge from one artifact to another.</summary>
/// <param name="SourceId">Source artifact id.</param>
/// <param name="Relation">Relation name.</param>
/// <param name="TargetId">Target artifact id.</param>
public sealed record LinkOperation(string SourceId, string Relation, string TargetId)
    : PatchOperation;
