namespace Reactifact;

/// <summary>One provenance edge captured in an <see cref="AuditReport"/>.</summary>
/// <param name="SourceId">Source artifact id.</param>
/// <param name="Relation">Relation name.</param>
/// <param name="TargetId">Target artifact id.</param>
public sealed record AuditRelation(string SourceId, string Relation, string TargetId);
