namespace Reactifact;

/// <summary>One artifact that differs between two merged contexts.</summary>
/// <param name="ArtifactId">Artifact id present in both contexts.</param>
/// <param name="CurrentHash">Content hash in the current context.</param>
/// <param name="OtherHash">Content hash in the other context.</param>
public sealed record MergeConflict(string ArtifactId, string CurrentHash, string OtherHash);
