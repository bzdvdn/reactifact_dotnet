namespace Reactifact.AI;

/// <summary>Configuration for <see cref="LLMStepExtensions.AddLLMStep{TInput, TOut}"/>.</summary>
public sealed class LLMStepOptions
{
    /// <summary>Optional prompt template rendered from the source payload.</summary>
    public PromptTemplate? Prompt { get; init; }

    /// <summary>Optional system prompt sent with every request.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Optional model id.</summary>
    public string? Model { get; init; }

    /// <summary>Optional sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Optional maximum output tokens.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>Extra structured-output instructions.</summary>
    public string? Instructions { get; init; }

    /// <summary>Maximum structured-output parse attempts (default 2).</summary>
    public int MaxAttempts { get; init; } = 2;

    /// <summary>Node priority inside the generation.</summary>
    public int Priority { get; init; }
}
