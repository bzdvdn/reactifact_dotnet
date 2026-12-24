namespace Reactifact;

/// <summary>Mutable-by-update draft metadata read by the reflection recipe.</summary>
public interface IReflectionDraft
{
    /// <summary>Id of the topic artifact this draft answers.</summary>
    string TopicId { get; init; }

    /// <summary>Current reflection round (0 for the initial draft).</summary>
    int Round { get; init; }

    /// <summary>Lifecycle status, for example <c>draft</c> or <c>accepted</c>.</summary>
    string Status { get; init; }
}
