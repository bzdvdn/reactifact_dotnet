namespace Reactifact.AI;

/// <summary>Serializable state of a tool loop, including a pending approval call.</summary>
public sealed record ToolLoopState
{
    /// <summary>Transcript messages accumulated so far.</summary>
    public IReadOnlyList<LLMMessage> Messages { get; init; } = [];

    /// <summary>Tool call waiting for approval, or null.</summary>
    public LLMToolCall? PendingCall { get; init; }

    /// <summary>Clarifying question waiting for a human answer, or null.</summary>
    public string? PendingQuestionText { get; init; }

    /// <summary>Number of clarifying questions asked so far.</summary>
    public int Asks { get; init; }

    /// <summary>Further calls from the same assistant message to process after the pending one.</summary>
    public IReadOnlyList<LLMToolCall> PendingRemaining { get; init; } = [];

    /// <summary>Number of model calls made so far.</summary>
    public int Iterations { get; init; }

    /// <summary>Number of tool executions performed so far.</summary>
    public int ToolCallsExecuted { get; init; }

    /// <summary>Observations collected before a pause, when serialized/resumed.</summary>
    public IReadOnlyList<ToolObservation> Observations { get; init; } = [];

    /// <summary>Prompt tokens consumed by the loop so far.</summary>
    public long PromptTokens { get; init; }

    /// <summary>Completion tokens consumed by the loop so far.</summary>
    public long CompletionTokens { get; init; }

    /// <summary>Total prompt + completion tokens consumed by the loop so far.</summary>
    public long TotalTokens => PromptTokens + CompletionTokens;

    /// <summary>Cost accounted by the loop so far through the configured <see cref="Pricer"/>.</summary>
    public double Cost { get; init; }
}
