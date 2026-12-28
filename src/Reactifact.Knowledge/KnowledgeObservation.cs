using Reactifact;

namespace Reactifact.Knowledge;

/// <summary>
/// Best-effort tracing helpers for knowledge collaborators (Python
/// <c>reactifact.observe</c> parity). Outside an active traced node every
/// helper simply delegates to the wrapped call.
/// </summary>
public static class KnowledgeObservation
{
    /// <summary>Embeds one chunk and records an <c>embedding</c> operation.</summary>
    public static async ValueTask<IReadOnlyList<float>> EmbedAsync(
        IKnowledgeEmbedder embedder,
        Chunk chunk,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(embedder);
        ArgumentNullException.ThrowIfNull(chunk);
        var attributes = EmbedderAttributes(embedder, 1, chunk.Text?.Length ?? 0);
        var cache = CacheSnapshot(embedder);
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Embedding,
            $"{embedder.GetType().Name}.embed",
            attributes);
        try
        {
            var vector = await embedder.EmbedAsync(chunk, cancellationToken).ConfigureAwait(false);
            AddEmbeddingResult(attributes, vector.Count, embedder, cache);
            scope?.Finish(ok: true, attributes: attributes);
            return vector;
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    /// <summary>Embeds a batch of chunks and records one <c>embedding</c> operation.</summary>
    public static async ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedBatchAsync(
        IKnowledgeEmbedder embedder,
        IReadOnlyList<Chunk> chunks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(embedder);
        ArgumentNullException.ThrowIfNull(chunks);
        var attributes = EmbedderAttributes(
            embedder,
            chunks.Count,
            chunks.Sum(chunk => chunk.Text?.Length ?? 0));
        var cache = CacheSnapshot(embedder);
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Embedding,
            $"{embedder.GetType().Name}.embed_batch",
            attributes);
        try
        {
            var vectors = await embedder.EmbedBatchAsync(chunks, cancellationToken).ConfigureAwait(false);
            AddEmbeddingResult(attributes, vectors.Count > 0 ? vectors[0].Count : null, embedder, cache);
            scope?.Finish(ok: true, attributes: attributes);
            return vectors;
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    /// <summary>Runs a vector search and records an <c>index</c> operation.</summary>
    public static async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(
        IIndexer index,
        IReadOnlyList<float> vector,
        IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["operation"] = "search",
            ["top_k"] = query?.TopK ?? 5,
        };
        if (!string.IsNullOrEmpty(query?.SourceId))
        {
            attributes["source_id"] = query!.SourceId;
        }
        if (query?.Filters is { Count: > 0 } filters)
        {
            attributes["filters_count"] = filters.Count;
        }
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Index,
            $"{index.GetType().Name}.search",
            attributes);
        try
        {
            var hits = await index.SearchAsync(vector, query, cancellationToken).ConfigureAwait(false);
            attributes["hits"] = hits.Count;
            scope?.Finish(ok: true, attributes: attributes);
            return hits;
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    /// <summary>Runs a keyword search and records an <c>index</c> operation.</summary>
    public static async ValueTask<IReadOnlyList<SearchHit>> KeywordSearchAsync(
        IKeywordIndexer index,
        string text,
        IndexQuery? query = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["operation"] = "keyword_search",
            ["chars"] = text?.Length ?? 0,
            ["top_k"] = query?.TopK ?? 5,
        };
        if (!string.IsNullOrEmpty(text))
        {
            attributes["query"] = text;
        }
        if (!string.IsNullOrEmpty(query?.SourceId))
        {
            attributes["source_id"] = query!.SourceId;
        }
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Index,
            $"{index.GetType().Name}.keyword_search",
            attributes);
        try
        {
            var hits = await index.KeywordSearchAsync(text ?? "", query, cancellationToken).ConfigureAwait(false);
            attributes["hits"] = hits.Count;
            scope?.Finish(ok: true, attributes: attributes);
            return hits;
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    /// <summary>Records an index upsert operation.</summary>
    public static async ValueTask UpsertAsync(
        IIndexer index,
        Chunk chunk,
        IReadOnlyList<float> vector,
        string sourceId,
        string artifactHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Index,
            $"{index.GetType().Name}.upsert",
            new Dictionary<string, object?> { ["operation"] = "upsert", ["source_id"] = sourceId, ["dimensions"] = vector.Count });
        try
        {
            await index.UpsertAsync(chunk, vector, sourceId, artifactHash, cancellationToken).ConfigureAwait(false);
            scope?.Finish(ok: true);
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    /// <summary>Records an index reconcile operation.</summary>
    public static async ValueTask ReconcileAsync(
        IIndexer index,
        string sourceId,
        IReadOnlyDictionary<string, string> current,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        using var scope = ReactifactTelemetry.StartOperation(
            OperationKinds.Index,
            $"{index.GetType().Name}.reconcile",
            new Dictionary<string, object?> { ["operation"] = "reconcile", ["source_id"] = sourceId, ["current"] = current.Count });
        try
        {
            await index.ReconcileAsync(sourceId, current, cancellationToken).ConfigureAwait(false);
            scope?.Finish(ok: true);
        }
        catch (Exception ex)
        {
            scope?.Fail(ex.Message);
            throw;
        }
    }

    private static Dictionary<string, object?> EmbedderAttributes(
        IKnowledgeEmbedder embedder,
        int texts,
        int chars)
    {
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["texts"] = texts,
            ["chars"] = chars,
        };
        if (!string.IsNullOrWhiteSpace(embedder.Signature))
        {
            attributes["provider_signature"] = embedder.Signature;
        }
        return attributes;
    }

    private static (int Hits, int Misses)? CacheSnapshot(IKnowledgeEmbedder embedder) =>
        embedder is CachingEmbedder caching ? (caching.CacheHits, caching.CacheMisses) : null;

    private static void AddEmbeddingResult(
        Dictionary<string, object?> attributes,
        int? dimensions,
        IKnowledgeEmbedder embedder,
        (int Hits, int Misses)? cacheBefore)
    {
        if (dimensions is > 0)
        {
            attributes["dimensions"] = dimensions.Value;
        }
        if (cacheBefore is { } before && embedder is CachingEmbedder caching)
        {
            attributes["cached"] = caching.CacheHits - before.Hits;
            attributes["embedded"] = caching.CacheMisses - before.Misses;
        }
    }
}
