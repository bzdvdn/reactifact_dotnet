namespace Reactifact;

/// <summary>Creates an artifact, or refreshes it when the id already exists.</summary>
/// <param name="Id">Artifact id.</param>
/// <param name="Data">Artifact payload.</param>
public sealed record CreateOperation(string Id, object Data) : PatchOperation
{
    internal bool Unconstrained { get; init; }
}
