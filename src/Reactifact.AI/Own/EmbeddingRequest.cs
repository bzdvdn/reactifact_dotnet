namespace Reactifact.AI;

/// <summary>Request to embed one or more text inputs.</summary>
public sealed record EmbeddingRequest
{
    /// <summary>Input texts in order.</summary>
    public IReadOnlyList<string> Inputs { get; init; } = [];

    /// <summary>Optional model id overriding the embedder default.</summary>
    public string? Model { get; init; }
}
