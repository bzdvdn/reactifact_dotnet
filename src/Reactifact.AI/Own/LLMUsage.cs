namespace Reactifact.AI;

/// <summary>Token usage reported by a provider.</summary>
/// <param name="PromptTokens">Input/prompt tokens, when reported.</param>
/// <param name="CompletionTokens">Output/completion tokens, when reported.</param>
/// <param name="CachedTokens">Cached input tokens, when reported.</param>
public sealed record LLMUsage(long? PromptTokens, long? CompletionTokens, long? CachedTokens = null)
{
    /// <summary>Total tokens when both counters are known.</summary>
    public long? TotalTokens => PromptTokens is { } prompt && CompletionTokens is { } completion
        ? prompt + completion
        : null;
}
