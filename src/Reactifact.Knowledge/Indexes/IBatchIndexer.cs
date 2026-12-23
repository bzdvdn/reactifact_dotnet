namespace Reactifact.Knowledge;

/// <summary>Optional bulk upsert capability.</summary>
public interface IBatchIndexer
{
    /// <summary>Upserts a batch of chunks with vectors and artifact hashes.</summary>
    ValueTask UpsertBatchAsync(IReadOnlyList<(Chunk Chunk, IReadOnlyList<float> Vector, string ArtifactHash)> items,
        string sourceId, CancellationToken cancellationToken = default);
}
