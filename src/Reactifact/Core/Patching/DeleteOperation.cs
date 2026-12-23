namespace Reactifact;

/// <summary>Removes an active artifact from the context.</summary>
/// <param name="Id">Artifact id.</param>
public sealed record DeleteOperation(string Id) : PatchOperation;
