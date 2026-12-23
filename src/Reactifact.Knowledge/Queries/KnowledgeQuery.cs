namespace Reactifact.Knowledge;

/// <summary>Query helpers for a bare index (dense/hybrid/MMR/rerank/max-per-document).</summary>
public static class KnowledgeQuery
{
    /// <summary>Retrieves hits for query text using the supplied embedder and index.</summary>
    public static async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(
        IIndexer index,
        IKnowledgeEmbedder embedder,
        string text,
        int topK = 5,
        IReadOnlyDictionary<string, string>? filters = null,
        bool hybrid = false,
        IReadOnlyList<string>? principals = null,
        double? minScore = null,
        KnowledgeReranker? rerank = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(embedder);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ConfigException("query text must not be empty");
        }
        var vector = await embedder.EmbedAsync(new Chunk { Text = text, SourceUri = "knowledge:query" },
            cancellationToken).ConfigureAwait(false);
        return await QueryByVectorAsync(index, embedder, vector, text, topK, filters, hybrid, principals,
            minScore, rerank, maxPerDocument, mmr, sourceId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Retrieves hits for an already-computed query vector.</summary>
    public static async ValueTask<IReadOnlyList<SearchHit>> QueryByVectorAsync(
        IIndexer index,
        IKnowledgeEmbedder embedder,
        IReadOnlyList<float> vector,
        string? queryText = null,
        int topK = 5,
        IReadOnlyDictionary<string, string>? filters = null,
        bool hybrid = false,
        IReadOnlyList<string>? principals = null,
        double? minScore = null,
        KnowledgeReranker? rerank = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(embedder);
        if (vector.Count == 0)
        {
            throw new ConfigException("query vector must not be empty");
        }
        if (topK < 1)
        {
            throw new ConfigException("topK must be >= 1");
        }
        if (maxPerDocument is < 1)
        {
            throw new ConfigException("maxPerDocument must be >= 1");
        }
        if (hybrid && minScore is not null)
        {
            throw new ConfigException("minScore filters dense cosine results only; it cannot be combined with hybrid");
        }
        if (hybrid && string.IsNullOrEmpty(queryText))
        {
            throw new ConfigException("hybrid retrieval requires queryText for BM25");
        }
        if (rerank is not null && string.IsNullOrEmpty(queryText))
        {
            throw new ConfigException("rerank requires queryText");
        }
        var scope = new IndexQuery
        {
            TopK = topK * 4,
            Filters = filters,
            Principals = principals,
            SourceId = sourceId,
        };
        IReadOnlyList<SearchHit> hits;
        if (hybrid)
        {
            if (index is not IKeywordIndexer keyword)
            {
                throw new ConfigException("hybrid=True requires an index that supports keyword search");
            }
            var dense = await index.SearchAsync(vector, scope, cancellationToken).ConfigureAwait(false);
            var denseRanked = dense.Select((hit, position) => hit with
            {
                DenseRank = position + 1,
                ScoreKind = "dense",
            }).ToArray();
            var lexical = await keyword.KeywordSearchAsync(queryText!, scope, cancellationToken).ConfigureAwait(false);
            var keywordRanked = lexical.Select((hit, position) => hit with
            {
                KeywordRank = position + 1,
                ScoreKind = "dense",
            }).ToArray();
            hits = ReciprocalRankFusion.Fuse(60, denseRanked, keywordRanked);
        }
        else
        {
            var dense = await index.SearchAsync(vector, scope, cancellationToken).ConfigureAwait(false);
            hits = dense.Select((hit, position) => hit with
            {
                DenseRank = position + 1,
                ScoreKind = "dense",
            }).ToArray();
            if (minScore is { } threshold)
            {
                hits = hits.Where(hit => hit.Score >= threshold).ToArray();
            }
        }
        if (maxPerDocument is { } cap)
        {
            hits = CapPerDocument(hits, cap);
        }
        if (mmr is not null)
        {
            var vectors = await embedder.EmbedBatchAsync(
                hits.Select(hit => new Chunk { Text = hit.Text, SourceUri = hit.SourceUri }).ToArray(),
                cancellationToken).ConfigureAwait(false);
            hits = MmrSelector.Select(vector, hits, vectors, topK, mmr.Lambda);
        }
        if (rerank is not null)
        {
            var ranked = await rerank(queryText!, hits, topK, cancellationToken).ConfigureAwait(false);
            hits = ranked.Take(topK).Select((hit, position) => hit with { RerankRank = position + 1 }).ToArray();
        }
        else
        {
            hits = hits.Take(topK).ToArray();
        }
        return hits;
    }

    /// <summary>Document-level relevance key (metadata documentId, then source_uri).</summary>
    public static string DocumentKey(SearchHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        foreach (var name in new[] { "documentId", "document_id" })
        {
            if (hit.Metadata.TryGetValue(name, out var value) && value is not null)
            {
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? hit.SourceUri;
            }
        }
        return hit.SourceUri;
    }

    /// <summary>Chunk-level relevance key (stable chunk id).</summary>
    public static string ChunkKey(SearchHit hit) => hit.ChunkId.ToString();

    private static IReadOnlyList<SearchHit> CapPerDocument(IReadOnlyList<SearchHit> hits, int cap)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<SearchHit>();
        foreach (var hit in hits)
        {
            var key = DocumentKey(hit);
            var count = counts.GetValueOrDefault(key);
            if (count >= cap)
            {
                continue;
            }
            counts[key] = count + 1;
            result.Add(hit);
        }
        return result;
    }
}
