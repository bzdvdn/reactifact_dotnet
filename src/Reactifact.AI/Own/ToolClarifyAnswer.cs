namespace Reactifact.AI;

/// <summary>Human answer to a clarifying <see cref="PendingQuestion"/> from a tool agent.</summary>
/// <param name="Answer">Free-form answer text.</param>
public sealed record ToolClarifyAnswer(string Answer);
