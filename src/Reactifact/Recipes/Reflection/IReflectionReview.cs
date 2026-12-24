namespace Reactifact;

/// <summary>Critic review metadata read by the reflection recipe.</summary>
public interface IReflectionReview
{
    /// <summary>Id of the topic artifact reviewed.</summary>
    string TopicId { get; init; }

    /// <summary>Round the review belongs to.</summary>
    int Round { get; init; }

    /// <summary>Critique score in 0..1.</summary>
    double Score { get; init; }

    /// <summary>Actionable feedback passed to the rewrite hook.</summary>
    string Feedback { get; init; }
}
