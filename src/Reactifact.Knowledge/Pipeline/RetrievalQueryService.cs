using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Reactifact.Knowledge;

/// <summary>
/// Query-side retrieval: embedding, dense/hybrid (RRF) search, score and
/// per-document filters, MMR diversity and optional reranking.
/// </summary>
internal sealed class RetrievalQueryService(IIndexer index, IKnowledgeEmbedder embedder, string sourceId)
{
    public async ValueTask<IReadOnlyList<SearchHit>> QueryAsync(
        string text,
        int topK,
        IReadOnlyDictionary<string, string>? filters,
        bool hybrid,
        IReadOnlyList<string>? principals,
        double? minScore,
        KnowledgeReranker? rerank,
        int? maxPerDocument,
        MMR? mmr,
        IKnowledgeEmbedder? queryEmbedder,
        string? querySourceId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ConfigException("query text must not be empty");
        }
        ValidateQuery(topK, minScore, hybrid, maxPerDocument);
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Query");
        var watch = Stopwatch.StartNew();
        var effectiveEmbedder = queryEmbedder ?? embedder;
        var chunk = new Chunk { Text = text, SourceUri = "knowledge:query" };
        var vector = await effectiveEmbedder.EmbedAsync(chunk, cancellationToken).ConfigureAwait(false);
        var hits = await QueryByVectorAsync(
            vector, text, topK, filters, hybrid, principals, minScore, rerank, maxPerDocument, mmr,
            effectiveEmbedder, querySourceId, cancellationToken).ConfigureAwait(false);
        logger.LogDebug(
            "knowledge query completed source={SourceId} top_k={TopK} hybrid={Hybrid} hits={Hits} duration_ms={DurationMs}",
            querySourceId ?? sourceId, topK, hybrid, hits.Count, watch.Elapsed.TotalMilliseconds);
        return hits;
    }

    public async ValueTask<IReadOnlyList<SearchHit>> QueryByVectorAsync(
        IReadOnlyList<float> vector,
        string? queryText,
        int topK,
        IReadOnlyDictionary<string, string>? filters,
        bool hybrid,
        IReadOnlyList<string>? principals,
        double? minScore,
        KnowledgeReranker? rerank,
        int? maxPerDocument,
        MMR? mmr,
        IKnowledgeEmbedder? queryEmbedder,
        string? querySourceId,
        CancellationToken cancellationToken)
    {
        if (vector.Count == 0)
        {
            throw new ConfigException("query vector must not be empty");
        }
        ValidateQuery(topK, minScore, hybrid, maxPerDocument);
        if (hybrid && string.IsNullOrEmpty(queryText))
        {
            throw new ConfigException("hybrid retrieval requires queryText for BM25");
        }
        if (rerank is not null && string.IsNullOrEmpty(queryText))
        {
            throw new ConfigException("rerank requires queryText");
        }
        // The pipeline always has an embedder for MMR; query-only helpers pass one explicitly.
        var effectiveSource = querySourceId ?? sourceId;
        var scope = new IndexQuery
        {
            TopK = topK * 4,
            Filters = filters,
            Principals = principals,
            SourceId = effectiveSource,
        };
        IReadOnlyList<SearchHit> hits;
        if (hybrid)
        {
            if (index is not IKeywordIndexer keyword)
            {
                throw new ConfigException("hybrid=True requires an index that supports keyword search");
            }
            var dense = await index.SearchAsync(vector, scope, cancellationToken).ConfigureAwait(false);
            var denseRanked = dense.Select((hit, position) => hit with { DenseRank = position + 1, ScoreKind = "dense" }).ToArray();
            var lexical = await keyword.KeywordSearchAsync(queryText!, scope, cancellationToken).ConfigureAwait(false);
            var keywordRanked = lexical.Select((hit, position) => hit with { KeywordRank = position + 1, ScoreKind = "dense" }).ToArray();
            hits = ReciprocalRankFusion.Fuse(60, denseRanked, keywordRanked);
        }
        else
        {
            var dense = await index.SearchAsync(vector, scope, cancellationToken).ConfigureAwait(false);
            hits = dense.Select((hit, position) => hit with { DenseRank = position + 1, ScoreKind = "dense" }).ToArray();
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
            var activeEmbedder = queryEmbedder ?? embedder;
            var vectors = await activeEmbedder.EmbedBatchAsync(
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

    private static void ValidateQuery(int topK, double? minScore, bool hybrid, int? maxPerDocument)
    {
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
    }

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

    private static string DocumentKey(SearchHit hit)
    {
        foreach (var key in new[] { "documentId", "document_id" })
        {
            if (hit.Metadata.TryGetValue(key, out var value) && value is not null)
            {
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? hit.SourceUri;
            }
        }
        return hit.SourceUri;
    }
}
