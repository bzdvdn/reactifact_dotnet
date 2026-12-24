namespace Reactifact;

/// <summary>Final-artifact metadata read by the reflection recipe.</summary>
public interface IReflectionFinal
{
    /// <summary>Id of the topic artifact this final answers.</summary>
    string TopicId { get; init; }
}
