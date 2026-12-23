namespace Reactifact.AI;

/// <summary>Extension helpers for wrapping own-layer providers.</summary>
public static class LLMTracingExtensions
{
    /// <summary>
    /// Wraps a provider so every LLM call is recorded in the active
    /// <see cref="RunTrace"/> and emits a <c>reactifact.llm</c> activity.
    /// Returns the provider unchanged when it is already a
    /// <see cref="TracingLLMProvider"/>.
    /// </summary>
    public static ILLMProvider WithTracing(this ILLMProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider is TracingLLMProvider ? provider : new TracingLLMProvider(provider);
    }
}
