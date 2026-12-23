using System.Text;

namespace Reactifact.Knowledge;

/// <summary>
/// A core <see cref="ISource"/> backed by a knowledge pipeline/index. Search
/// returns ranked chunk refs; resolve returns the matched chunk, its section or
/// the whole document according to <see cref="Expand"/>.
/// </summary>
public class IndexSource : ISource
{
    private readonly KnowledgePipeline? _pipeline;
    private readonly IIndexer? _index;
    private readonly IKnowledgeEmbedder? _embedder;
    private readonly IDocumentArchive? _archive;
    private readonly string? _scopeSourceId;
    private readonly IReadOnlyList<string>? _principals;
    private readonly bool _requirePrincipals;
    private readonly Dictionary<string, SearchHit> _hits = new(StringComparer.Ordinal);
    private readonly Queue<string> _hitOrder = new();

    /// <summary>Creates an index source from a pipeline or from index + embedder.</summary>
    public IndexSource(
        KnowledgePipeline? pipeline = null,
        IIndexer? index = null,
        IKnowledgeEmbedder? embedder = null,
        IDocumentArchive? archive = null,
        string? scopeSourceId = null,
        string? sourceId = null,
        int topK = 10,
        bool hybrid = false,
        double? minScore = null,
        KnowledgeReranker? rerank = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        IReadOnlyList<string>? principals = null,
        bool requirePrincipals = false,
        string expand = "chunk",
        int maxHits = 256,
        int maxDocuments = 64)
    {
        if (pipeline is null && (index is null || embedder is null))
        {
            throw new ConfigException("IndexSource needs a pipeline, or both index and embedder");
        }
        if (expand is not ("chunk" or "section" or "document"))
        {
            throw new ConfigException("expand must be 'chunk', 'section' or 'document'");
        }
        _pipeline = pipeline;
        _index = index ?? pipeline?.Index;
        _embedder = embedder ?? pipeline?.Embedder;
        _archive = archive;
        _scopeSourceId = scopeSourceId;
        _principals = principals;
        _requirePrincipals = requirePrincipals;
        Expand = expand;
        TopK = topK;
        Hybrid = hybrid;
        MinScore = minScore;
        Rerank = rerank;
        MaxPerDocument = maxPerDocument;
        Mmr = mmr;
        MaxHits = Math.Max(1, maxHits);
        MaxDocuments = Math.Max(1, maxDocuments);
        SourceId = string.IsNullOrWhiteSpace(sourceId)
            ? (pipeline is not null ? $"knowledge:{pipeline.SourceId}" : "knowledge:index")
            : sourceId;
    }

    /// <inheritdoc />
    public string SourceId { get; }

    /// <inheritdoc />
    public bool Preferred => true;

    /// <summary>Default number of hits per search.</summary>
    public int TopK { get; }
    /// <summary>Use hybrid dense + keyword retrieval.</summary>
    public bool Hybrid { get; }
    /// <summary>Optional dense minimum score.</summary>
    public double? MinScore { get; }
    /// <summary>Optional reranker.</summary>
    public KnowledgeReranker? Rerank { get; }
    /// <summary>Optional per-document cap.</summary>
    public int? MaxPerDocument { get; }
    /// <summary>Optional MMR settings.</summary>
    public MMR? Mmr { get; }
    /// <summary>Expansion mode: chunk, section or document.</summary>
    public string Expand { get; }

    /// <summary>Maximum cached hits for resolve.</summary>
    public int MaxHits { get; }
    /// <summary>Maximum cached documents for resolve.</summary>
    public int MaxDocuments { get; }

    /// <summary>Query-only source over an existing index and embedder.</summary>
    public static IndexSource FromIndex(
        IIndexer index,
        IKnowledgeEmbedder embedder,
        IDocumentArchive? archive = null,
        string? scopeSourceId = null,
        string? sourceId = null,
        string expand = "chunk",
        bool hybrid = true)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(embedder);
        return new IndexSource(null, index, embedder, archive, scopeSourceId, sourceId,
            hybrid: hybrid, expand: expand);
    }

    /// <inheritdoc />
    public virtual async ValueTask<IReadOnlyList<SourceRef>> SearchAsync(
        string query, int limit = 10, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var principals = ResolvePrincipals();
        var top = limit > 0 ? limit : TopK;
        var hits = _pipeline is not null
            ? await _pipeline.QueryAsync(
                query, top, hybrid: Hybrid, principals: principals, minScore: MinScore,
                rerank: Rerank, maxPerDocument: MaxPerDocument, mmr: Mmr,
                cancellationToken: cancellationToken).ConfigureAwait(false)
            : await KnowledgeQuery.SearchAsync(
                _index!, _embedder!, query, top, hybrid: Hybrid, principals: principals,
                minScore: MinScore, rerank: Rerank, maxPerDocument: MaxPerDocument, mmr: Mmr,
                sourceId: _scopeSourceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var refs = new List<SourceRef>(hits.Count);
        foreach (var hit in hits)
        {
            RememberHit(hit);
            var metadata = new Dictionary<string, object?>(hit.Metadata)
            {
                ["retrieval"] = new Dictionary<string, object?>
                {
                    ["score_kind"] = hit.ScoreKind,
                    ["dense_rank"] = hit.DenseRank,
                    ["keyword_rank"] = hit.KeywordRank,
                    ["rerank_rank"] = hit.RerankRank,
                },
            };
            var title = hit.Metadata.TryGetValue("title", out var value) && value is not null
                ? Convert.ToString(value) ?? hit.SourceUri
                : hit.SourceUri;
            refs.Add(new SourceRef
            {
                SourceId = SourceId,
                Locator = hit.SourceUri,
                Fragment = hit.ChunkId.ToString(),
                Score = hit.Score,
                Title = title,
                Excerpt = hit.Text[..Math.Min(200, hit.Text.Length)],
                Metadata = metadata,
            });
        }
        return refs;
    }

    /// <inheritdoc />
    public virtual async ValueTask<object?> ResolveAsync(SourceRef reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (Expand == "chunk")
        {
            var key = string.IsNullOrEmpty(reference.Fragment) ? reference.Locator : reference.Fragment;
            if (_hits.TryGetValue(key, out var cached))
            {
                return cached.Text;
            }
            var archived = await ArchivedAsync(reference.Locator, cancellationToken).ConfigureAwait(false);
            if (archived is not null)
            {
                return DocumentText(archived);
            }
            var raw = await FetchRawAsync(reference.Locator, cancellationToken).ConfigureAwait(false)
                      ?? throw new KnowledgeException(
                          $"cannot resolve '{reference.Locator}': not in the last search and the connector did not return it");
            return Encoding.UTF8.GetString(raw.Data);
        }
        var document = await ResolveDocumentAsync(reference.Locator, cancellationToken).ConfigureAwait(false);
        if (Expand == "document")
        {
            return DocumentText(document);
        }
        return SectionText(document, SectionFor(reference, document));
    }

    /// <summary>Resolves a reference to the whole extracted document.</summary>
    public async ValueTask<Document> ResolveDocumentAsync(string uri, CancellationToken cancellationToken = default)
    {
        var archived = await ArchivedAsync(uri, cancellationToken).ConfigureAwait(false);
        if (archived is not null)
        {
            return archived;
        }
        if (_pipeline is null)
        {
            throw new KnowledgeException($"cannot expand '{uri}': query-only IndexSource needs an archive");
        }
        var raw = await FetchRawAsync(uri, cancellationToken).ConfigureAwait(false)
                  ?? throw new KnowledgeException($"cannot expand '{uri}': document not found");
        return await _pipeline.Extractor.ExtractAsync(raw, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renders a document as flat text with headings.</summary>
    public static string DocumentText(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var builder = new StringBuilder();
        foreach (var section in document.Sections)
        {
            if (builder.Length > 0)
            {
                builder.Append("\n\n");
            }
            if (!string.IsNullOrEmpty(section.Heading))
            {
                builder.Append("# ").Append(section.Heading).Append("\n\n");
            }
            builder.Append(section.Body);
        }
        return builder.ToString().Trim();
    }

    /// <summary>Renders one section as Markdown text.</summary>
    public static string SectionText(Document document, Section section)
    {
        _ = document;
        if (string.IsNullOrEmpty(section.Body))
        {
            return "";
        }
        return string.IsNullOrEmpty(section.Heading) ? section.Body : $"# {section.Heading}\n\n{section.Body}";
    }

    private IReadOnlyList<string>? ResolvePrincipals()
    {
        if (_principals is null && _requirePrincipals)
        {
            throw new ConfigException("IndexSource.requirePrincipals is set, but no principals were supplied");
        }
        return _principals;
    }

    private async ValueTask<Document?> ArchivedAsync(string uri, CancellationToken cancellationToken)
    {
        if (_archive is null)
        {
            return null;
        }
        return await _archive.GetAsync(uri, _pipeline?.SourceId ?? _scopeSourceId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask<RawDocument?> FetchRawAsync(string uri, CancellationToken cancellationToken)
    {
        if (_pipeline is null)
        {
            return null;
        }
        IReadOnlyList<RawDocument> documents;
        if (_pipeline.Connector is IListingConnector listing)
        {
            documents = await listing.FetchAsync(new HashSet<string>(StringComparer.Ordinal) { uri }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            documents = await _pipeline.Connector.FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        return documents.FirstOrDefault(document => string.Equals(document.Uri, uri, StringComparison.Ordinal));
    }

    private static Section SectionFor(SourceRef reference, Document document)
    {
        if (reference.Metadata.TryGetValue("section_index", out var indexValue) &&
            int.TryParse(Convert.ToString(indexValue), out var index) &&
            index >= 0 && index < document.Sections.Count)
        {
            return document.Sections[index];
        }
        if (reference.Metadata.TryGetValue("heading", out var headingValue) &&
            Convert.ToString(headingValue) is { Length: > 0 } heading)
        {
            foreach (var section in document.Sections)
            {
                if (string.Equals(section.Heading, heading, StringComparison.Ordinal))
                {
                    return section;
                }
            }
        }
        throw new KnowledgeException($"cannot expand '{reference.Locator}': section not found");
    }

    private void RememberHit(SearchHit hit)
    {
        var key = hit.ChunkId.ToString();
        _hits[key] = hit;
        _hitOrder.Enqueue(key);
        while (_hits.Count > MaxHits && _hitOrder.Count > 0)
        {
            var oldest = _hitOrder.Dequeue();
            _hits.Remove(oldest);
        }
    }
}
