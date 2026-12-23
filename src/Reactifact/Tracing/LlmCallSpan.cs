namespace Reactifact;

/// <summary>Trace record of one LLM chat call made during a run.</summary>
public sealed record LlmCallSpan
{
    /// <summary>Monotonic call order inside the run, starting at 1.</summary>
    public int Sequence { get; init; }

    /// <summary>Model id reported by the response or request, when known.</summary>
    public string? Model { get; init; }

    /// <summary>Prompt/input tokens reported by the provider, when known.</summary>
    public long? PromptTokens { get; init; }

    /// <summary>Completion/output tokens reported by the provider, when known.</summary>
    public long? CompletionTokens { get; init; }

    /// <summary>True when the call completed without an error.</summary>
    public bool Succeeded { get; init; }

    /// <summary>Error message when the call failed.</summary>
    public string? Error { get; init; }

    /// <summary>Wall-clock duration of the call in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>Node name that executed the call, when known.</summary>
    public string? Node { get; init; }

    /// <summary>Generation number that executed the call, when known.</summary>
    public int? Generation { get; init; }

    /// <summary>Wall-clock start time of the call, when recorded.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Provider name reported by the wrapper, when known.</summary>
    public string? Provider { get; init; }

    /// <summary>Assistant response text preview, when recorded.</summary>
    public string? Response { get; init; }

    /// <summary>Prompt transcript sent to the provider, when recorded.</summary>
    public IReadOnlyList<LlmMessageTrace> Messages { get; init; } = [];

    /// <summary>Tool names offered to the model, when recorded.</summary>
    public IReadOnlyList<string> AvailableTools { get; init; } = [];

    /// <summary>Tool calls requested by the assistant response, when recorded.</summary>
    public IReadOnlyList<LlmToolCallTrace> ToolCalls { get; init; } = [];

    /// <summary>Provider reasoning/thinking text, when recorded.</summary>
    public string? Reasoning { get; init; }
}
