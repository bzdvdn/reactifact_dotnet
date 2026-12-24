namespace Reactifact.AI;

/// <summary>Result of one <see cref="ToolLoop"/> pass.</summary>
public sealed class ToolLoopResult
{
    /// <summary>Why the pass stopped.</summary>
    public required ToolLoopStatus Status { get; init; }

    /// <summary>Loop state to persist or pass to <see cref="ToolLoop.ResumeAsync"/>.</summary>
    public required ToolLoopState State { get; init; }

    /// <summary>Explicit final answer text when it differs from the transcript (for example fallback text).</summary>
    public string? FinalAnswer { get; init; }

    /// <summary>Final assistant text when <see cref="Status"/> is <see cref="ToolLoopStatus.Completed"/>.</summary>
    public string? FinalText => FinalAnswer ?? State.Messages.LastOrDefault(message => message.Role == LLMRole.Assistant)?.Content;

    /// <summary>Pending tool call when waiting for approval, or null.</summary>
    public LLMToolCall? PendingCall => State.PendingCall;

    /// <summary>Pending clarifying question when waiting for clarification, or null.</summary>
    public string? PendingQuestion => State.PendingQuestionText;

    /// <summary>Full observations collected by the loop, in call order.</summary>
    public IReadOnlyList<ToolObservation> Observations { get; init; } = [];

    /// <summary>Normalized stop reason: completed, max_rounds, budget or fallback.</summary>
    public string StopReason { get; init; } = "completed";

    /// <summary>Budget limit that stopped the loop, when any.</summary>
    public ToolLoopBudgetSource? BudgetSource { get; init; }

    /// <summary>Last usable assistant text observed during the run.</summary>
    public string LastAssistantText { get; init; } = "";

    /// <summary>Human-readable failure detail, when the loop stopped without a usable answer.</summary>
    public string? Error { get; init; }

    /// <summary>Tool names used in call order.</summary>
    public IReadOnlyList<string> ToolsUsed => Observations.Select(observation => observation.Tool).ToArray();

    /// <summary>Prompt tokens consumed by the loop.</summary>
    public long PromptTokens => State.PromptTokens;

    /// <summary>Completion tokens consumed by the loop.</summary>
    public long CompletionTokens => State.CompletionTokens;

    /// <summary>Total prompt + completion tokens consumed by the loop.</summary>
    public long TotalTokens => State.TotalTokens;

    /// <summary>Cost accounted by the loop through the configured <see cref="Pricer"/>.</summary>
    public double Cost => State.Cost;
}
