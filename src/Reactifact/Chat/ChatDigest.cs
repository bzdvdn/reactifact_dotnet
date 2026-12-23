namespace Reactifact;

/// <summary>Default rolling summary artifact created by <see cref="ChatMemory"/>.</summary>
/// <param name="Text">Accumulated conversation digest text.</param>
public sealed record ChatDigest(string Text);
