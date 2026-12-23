namespace Reactifact.AI;

/// <summary>Embedding vectors returned for an <see cref="EmbeddingRequest"/>.</summary>
public sealed record EmbeddingResponse
{
    /// <summary>Vectors in input order.</summary>
    public IReadOnlyList<float[]> Vectors { get; init; } = [];

    /// <summary>Model id reported by the provider, when available.</summary>
    public string? Model { get; init; }

    /// <summary>Token usage reported by the provider, when available.</summary>
    public EmbeddingUsage? Usage { get; init; }
}
