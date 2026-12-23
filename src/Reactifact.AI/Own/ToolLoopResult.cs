namespace Reactifact.AI;

/// <summary>Result of one <see cref="ToolLoop"/> pass.</summary>
public sealed class ToolLoopResult
{
    /// <summary>Why the pass stopped.</summary>
    public required ToolLoopStatus Status { get; init; }

    /// <summary>Loop state to persist or pass to <see cref="ToolLoop.ResumeAsync"/>.</summary>
    public required ToolLoopState State { get; init; }

    /// <summary>Final assistant text when <see cref="Status"/> is <see cref="ToolLoopStatus.Completed"/>.</summary>
    public string? FinalText => State.Messages.LastOrDefault(message => message.Role == LLMRole.Assistant)?.Content;

    /// <summary>Pending tool call when waiting for approval, or null.</summary>
    public LLMToolCall? PendingCall => State.PendingCall;
}
