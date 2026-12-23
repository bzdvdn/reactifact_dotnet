namespace Reactifact;

/// <summary>A provenance edge recorded as part of a node span.</summary>
/// <param name="SourceId">Source artifact id.</param>
/// <param name="SourceType">Stable type id of the source artifact.</param>
/// <param name="Relation">Relation name.</param>
/// <param name="TargetId">Target artifact id.</param>
/// <param name="TargetType">Stable type id of the target artifact.</param>
public sealed record TraceRelation(
    string SourceId,
    string SourceType,
    string Relation,
    string TargetId,
    string TargetType);
