namespace Reactifact.Knowledge;

/// <summary>Splits canonical content into embeddable chunks.</summary>
public interface IChunker
{
    /// <summary>Pipeline fingerprint of this chunker configuration.</summary>
    string Signature { get; }

    /// <summary>Splits a document into chunks in order.</summary>
    ValueTask<IReadOnlyList<Chunk>> ChunkAsync(Document document, CancellationToken cancellationToken = default);
}
