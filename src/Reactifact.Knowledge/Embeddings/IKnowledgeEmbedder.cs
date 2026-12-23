namespace Reactifact.Knowledge;

/// <summary>Maps chunks to fixed-size vectors.</summary>
public interface IKnowledgeEmbedder
{
    /// <summary>Pipeline fingerprint of this embedder configuration.</summary>
    string Signature { get; }

    /// <summary>Embeds one chunk.</summary>
    ValueTask<IReadOnlyList<float>> EmbedAsync(Chunk chunk, CancellationToken cancellationToken = default);

    /// <summary>Embeds chunks, preserving input order.</summary>
    ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedBatchAsync(
        IReadOnlyList<Chunk> chunks,
        CancellationToken cancellationToken = default);
}
