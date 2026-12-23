namespace Reactifact.Knowledge;

/// <summary>Persists chunk vectors with idempotent upserts and reconciliation.</summary>
public interface IIndexer
{
    /// <summary>Inserts or replaces one point by deterministic chunk id.</summary>
    ValueTask UpsertAsync(Chunk chunk, IReadOnlyList<float> vector, string sourceId, string artifactHash,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes points for a source that are no longer current.</summary>
    ValueTask ReconcileAsync(string sourceId, IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default);

    /// <summary>Ranks points by cosine similarity to a query vector.</summary>
    ValueTask<IReadOnlyList<SearchHit>> SearchAsync(IReadOnlyList<float> vector, IndexQuery? query = null,
        CancellationToken cancellationToken = default);
}
