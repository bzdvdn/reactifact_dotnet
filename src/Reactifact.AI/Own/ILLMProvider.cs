namespace Reactifact.AI;

/// <summary>
/// Provider-agnostic LLM contract (the framework-owned counterpart of
/// Microsoft.Extensions.AI's <c>IChatClient</c>).
/// </summary>
public interface ILLMProvider
{
    /// <summary>Performs one chat completion (text and/or tool calls).</summary>
    ValueTask<LLMResponse> CompleteAsync(LLMRequest request, CancellationToken cancellationToken = default);

    /// <summary>Performs a streaming chat completion.</summary>
    IAsyncEnumerable<LLMStreamEvent> StreamAsync(LLMRequest request, CancellationToken cancellationToken = default);
}
