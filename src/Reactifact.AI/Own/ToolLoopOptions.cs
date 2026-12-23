namespace Reactifact.AI;

/// <summary>Limits and defaults for a <see cref="ToolLoop"/> run.</summary>
public sealed class ToolLoopOptions
{
    /// <summary>Maximum number of model calls in the loop (default 8).</summary>
    public int MaxIterations { get; init; } = 8;

    /// <summary>Maximum number of tool executions in the loop (default 16).</summary>
    public int MaxToolCalls { get; init; } = 16;

    /// <summary>Optional model id sent with every request.</summary>
    public string? Model { get; init; }

    /// <summary>Optional system prompt sent with every request.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Optional sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Optional maximum output tokens.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>Optional provider-native response format forwarded with every request.</summary>
    public System.Text.Json.JsonElement? ResponseFormat { get; init; }

    /// <summary>When true, call the provider's streaming API and emit text/reasoning/tool deltas.</summary>
    public bool Stream { get; init; }

    /// <summary>How a final answer is produced after reaching a budget or round limit.</summary>
    public ToolLoopFinalAnswerMode FinalAnswerOnBudget { get; init; } = ToolLoopFinalAnswerMode.Always;

    /// <summary>Optional truncation limit for model-facing tool output (full output stays in observations).</summary>
    public int? MaxObservationChars { get; init; }

    /// <summary>Optional number of newest tool observations kept inline; older ones are folded.</summary>
    public int? KeepRecentObservations { get; init; }

    /// <summary>Optional declarative tool policy evaluated before approval gates and execution.</summary>
    public IToolPolicy? ToolPolicy { get; init; }

    /// <summary>Optional custom guard returning a reason to block a call, or null to allow it.</summary>
    public Func<LLMTool, LLMToolCall, CancellationToken, ValueTask<string?>>? GuardTool { get; init; }

    /// <summary>Optional per-round tool selector returning a tool list (or null for all tools).</summary>
    public Func<ToolSelectionContext, CancellationToken, ValueTask<IReadOnlyList<LLMTool>?>>? ToolSelector { get; init; }

    /// <summary>Optional history compaction hook called after each round's tool results are appended.</summary>
    public Func<IReadOnlyList<LLMMessage>, IReadOnlyList<ToolObservation>, int, CancellationToken, ValueTask<IReadOnlyList<LLMMessage>>>? CompactHistory { get; init; }

    /// <summary>Optional callback receiving typed lifecycle events.</summary>
    public Action<ToolLoopEvent>? OnEvent { get; init; }

    /// <summary>Optional callback receiving each full observation before history compaction.</summary>
    public Action<ToolObservation>? OnToolResult { get; init; }
}
