namespace Reactifact;

/// <summary>Replaces the payload of an existing artifact with a new version.</summary>
/// <param name="Id">Artifact id.</param>
/// <param name="Data">New artifact payload.</param>
/// <param name="ExpectedVersion">Optional optimistic-concurrency guard.</param>
public sealed record UpdateOperation(string Id, object Data, int? ExpectedVersion = null)
    : PatchOperation
{
    internal bool Unconstrained { get; init; }
}
