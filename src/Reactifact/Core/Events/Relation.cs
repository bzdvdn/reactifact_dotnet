namespace Reactifact;

/// <summary>A directed provenance edge: source artifact — relation → target artifact.</summary>
/// <param name="SourceId">Id of the artifact the edge starts at.</param>
/// <param name="RelationName">Relation name, for example <see cref="Relations.DerivedFrom"/>.</param>
/// <param name="TargetId">Id of the artifact the edge points at.</param>
public sealed record Relation(string SourceId, string RelationName, string TargetId);
