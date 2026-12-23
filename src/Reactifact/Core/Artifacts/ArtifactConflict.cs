namespace Reactifact;

/// <summary>
/// Thrown when an optimistic-concurrency check expects a different artifact
/// version than the one currently stored.
/// </summary>
/// <param name="artifactId">Artifact whose version conflicted.</param>
/// <param name="expected">Version the writer expected.</param>
/// <param name="actual">Version currently stored, or null when absent.</param>
public sealed class ArtifactConflict(string artifactId, int expected, int? actual)
    : Exception(
        $"artifact '{artifactId}' version conflict: expected {expected}, actual " +
        (actual is null ? "absent" : actual.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
{
    /// <summary>Artifact whose version conflicted.</summary>
    public string ArtifactId { get; } = artifactId;

    /// <summary>Version the writer expected.</summary>
    public int Expected { get; } = expected;

    /// <summary>Version currently stored, or null when the artifact is absent.</summary>
    public int? Actual { get; } = actual;
}
