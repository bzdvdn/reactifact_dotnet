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

    /// <summary>Retry tool invocations that throw an exception up to <see cref="ToolRetryAttempts"/> attempts.</summary>
    public bool RetryToolErrors { get; init; }

    /// <summary>Total tool execution attempts when <see cref="RetryToolErrors"/> is enabled (default 2).</summary>
    public int ToolRetryAttempts { get; init; } = 2;

    /// <summary>Base delay between tool retry attempts (default 500 ms, exponential backoff).</summary>
    public TimeSpan ToolRetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Optional fallback producing an answer when final text looks like tool-call markup.</summary>
    public Func<IReadOnlyList<LLMMessage>, string, CancellationToken, ValueTask<string?>>? Fallback { get; init; }

    /// <summary>Optional redactor applied to tool output/error before it reaches the model.</summary>
    public Func<LLMTool, LLMToolCall, string, string>? RedactToolOutput { get; init; }

    /// <summary>Optional tool names that must be called before a final answer is accepted.</summary>
    public IReadOnlyList<string>? MandatoryTools { get; init; }

    /// <summary>Optional lazy tool catalog; the loop forks fresh state per run and exposes its visible/built-in tools.</summary>
    public LLMToolCatalog? Catalog { get; init; }

    /// <summary>Allow the model to ask the human clarifying questions via a JSON <c>{"type":"ask"}</c> reply.</summary>
    public bool AllowClarify { get; init; }

    /// <summary>Maximum clarifying questions one loop may ask (default 2).</summary>
    public int MaxAsks { get; init; } = 2;

    /// <summary>
    /// Optional per-loop budget (tokens/cost/time). When null the active
    /// <see cref="RuntimeResources.Budget"/> is used.
    /// </summary>
    public Budget? Budget { get; init; }

    /// <summary>Optional pricer used for cost accounting (falls back to <see cref="RuntimeResources.Pricer"/>).</summary>
    public Pricer? Pricer { get; init; }

    /// <summary>Optional quota key (defaults to the runtime resources quota key).</summary>
    public string? QuotaKey { get; init; }

    /// <summary>Progress message emitted before each model call (default <c>Thinking…</c>).</summary>
    public string ThinkingMessage { get; init; } = "Thinking…";

    /// <summary>Progress template emitted while a tool executes (default <c>Running tool '{tool}'…</c>).</summary>
    public string RunningToolMessage { get; init; } = "Running tool '{tool}'…";

    /// <summary>Progress template emitted when a paused tool call resumes (default <c>Resuming tool '{tool}'…</c>).</summary>
    public string ResumingToolMessage { get; init; } = "Resuming tool '{tool}'…";

    /// <summary>Progress template emitted while waiting for tool approval (default <c>Waiting for approval: {tool}</c>).</summary>
    public string WaitingForApprovalMessage { get; init; } = "Waiting for approval: {tool}";
}
