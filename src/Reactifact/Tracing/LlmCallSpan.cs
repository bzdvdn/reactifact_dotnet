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
}
