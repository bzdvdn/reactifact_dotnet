namespace Reactifact;

/// <summary>One step in a breadth-first provenance walk returned by <c>Context.Why</c>.</summary>
/// <param name="Relation">Relation followed to reach the artifact.</param>
/// <param name="Artifact">The reached artifact.</param>
/// <param name="Depth">Distance from the root artifact, starting at 1.</param>
public sealed record ProvenanceStep(string Relation, IArtifact Artifact, int Depth);
