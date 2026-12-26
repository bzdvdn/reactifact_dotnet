namespace Reactifact;

/// <summary>
/// Bounded conversation-memory policy for <see cref="Chat"/>. Keeps the last
/// <see cref="Keep"/> message artifacts of <see cref="MessageTypes"/> and can
/// fold pruned messages into a rolling summary artifact
/// (<see cref="DigestId"/>, default <see cref="ChatDigest"/>).
/// </summary>
public sealed class ChatMemory
{
    /// <summary>Artifact types considered conversation messages (subclasses included).</summary>
    public IReadOnlyList<Type> MessageTypes { get; init; } = [];

    /// <summary>Number of most recent message artifacts to retain; older ones are pruned.</summary>
    public int? Keep { get; init; }

    /// <summary>
    /// Optional summarizer called with application resources, the previous
    /// digest text and pruned artifacts; returns the new digest text or null.
    /// </summary>
    public Func<RuntimeResources, string, IReadOnlyList<IArtifact>, CancellationToken, ValueTask<string?>>? Summarize { get; init; }

    /// <summary>Builds the summary artifact from digest text; defaults to <see cref="ChatDigest"/>.</summary>
    public Func<string, object>? BuildSummary { get; init; }

    /// <summary>Stable artifact id of the rolling digest (default <c>digest</c>).</summary>
    public string DigestId { get; init; } = "digest";

    /// <summary>
    /// Optional number of most recent commit records retained in the session
    /// context; older history is compacted to bound long-lived session sizes.
    /// </summary>
    public int? KeepCommits { get; init; }

    /// <summary>
    /// Optional number of most recent artifact version snapshots retained per
    /// artifact in the session context; older snapshots are compacted.
    /// </summary>
    public int? KeepVersionsPerArtifact { get; init; }

    internal void Validate()
    {
        if (Keep is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Keep), "Keep must be non-negative");
        }
        if (Keep is null && Summarize is null &&
            KeepCommits is null && KeepVersionsPerArtifact is null)
        {
            throw new InvalidOperationException(
                "ChatMemory needs Keep, Summarize, KeepCommits or KeepVersionsPerArtifact");
        }
        if (Keep is not null && MessageTypes.Count == 0)
        {
            throw new InvalidOperationException("ChatMemory.Keep requires MessageTypes");
        }
        if (Summarize is not null && MessageTypes.Count == 0)
        {
            throw new InvalidOperationException("ChatMemory.Summarize requires MessageTypes");
        }
        if (KeepCommits is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(KeepCommits), "KeepCommits must be >= 1");
        }
        if (KeepVersionsPerArtifact is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(KeepVersionsPerArtifact),
                "KeepVersionsPerArtifact must be >= 1");
        }
        if (string.IsNullOrWhiteSpace(DigestId))
        {
            throw new InvalidOperationException("ChatMemory.DigestId must be non-empty");
        }
    }
}
