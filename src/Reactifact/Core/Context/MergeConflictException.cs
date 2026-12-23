namespace Reactifact;

/// <summary>Thrown when merging two contexts finds conflicting artifact content.</summary>
public sealed class MergeConflictException(IReadOnlyList<MergeConflict> conflicts)
    : Exception($"merge conflict on {conflicts.Count} artifact(s): " +
                string.Join(", ", conflicts.Select(conflict => conflict.ArtifactId)))
{
    /// <summary>The conflicting artifacts and their content hashes.</summary>
    public IReadOnlyList<MergeConflict> Conflicts { get; } = conflicts;
}
