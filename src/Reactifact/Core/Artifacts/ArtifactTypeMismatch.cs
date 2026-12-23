namespace Reactifact;

/// <summary>Occurs when an artifact id is used with a different payload type.</summary>
/// <param name="artifactId">Artifact id.</param>
/// <param name="expected">Type currently stored under the id.</param>
/// <param name="actual">Type requested by the caller.</param>
public sealed class ArtifactTypeMismatch(string artifactId, Type expected, Type actual)
    : Exception(
        $"artifact '{artifactId}' has type {expected.Name}, cannot use it as {actual.Name}")
{
    /// <summary>Artifact id.</summary>
    public string ArtifactId { get; } = artifactId;

    /// <summary>Type currently stored under the id.</summary>
    public Type Expected { get; } = expected;

    /// <summary>Type requested by the caller.</summary>
    public Type Actual { get; } = actual;
}
