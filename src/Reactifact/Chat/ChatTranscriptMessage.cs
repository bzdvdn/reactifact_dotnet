namespace Reactifact;

/// <summary>One message entry reconstructed from a persisted chat session.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Text">Message text.</param>
/// <param name="ArtifactId">Source artifact id, when applicable.</param>
/// <param name="Waiting">True when this entry represents a pending human question.</param>
/// <param name="QuestionId">Pending question id, when waiting.</param>
public sealed record ChatTranscriptMessage(
    string Role,
    string Text,
    string ArtifactId = "",
    bool Waiting = false,
    string? QuestionId = null);
