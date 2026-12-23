namespace Reactifact.AI;

/// <summary>One chat completion request to an <see cref="ILLMProvider"/>.</summary>
public sealed record LLMRequest
{
    /// <summary>Transcript messages in order.</summary>
    public IReadOnlyList<LLMMessage> Messages { get; init; } = [];

    /// <summary>Requested model id, or null for the provider default.</summary>
    public string? Model { get; init; }

    /// <summary>Tools exposed to the model.</summary>
    public IReadOnlyList<LLMTool> Tools { get; init; } = [];

    /// <summary>Optional system prompt (prepended to messages by providers).</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Maximum output tokens.</summary>
    public int? MaxOutputTokens { get; init; }
}
