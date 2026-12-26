using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>
/// Linear code-first ingestion pipeline: connector -> extract -> chunk -> embed -> index,
/// with optional incremental state, archive, batching, hybrid retrieval, MMR and rerank.
/// </summary>
public sealed class KnowledgePipeline
{
    private readonly IConnector _connector;
    private readonly IKnowledgeEmbedder _embedder;
    private readonly IExtractor _extractor;
    private readonly IChunker _chunker;
    private readonly IIndexer _index;
    private readonly IDocumentArchive? _archive;
    private readonly IReadOnlyList<string>? _acl;
    private readonly OffloadPolicy _offload;
    private readonly int _documentConcurrency;
    private readonly bool _capture;
    private readonly ICaptureStore? _captureStore;
    private readonly KnowledgeIngestion _ingestion;
    private readonly RetrievalQueryService _retrieval;

    /// <summary>Creates a pipeline from explicit collaborators.</summary>
    public KnowledgePipeline(
        IConnector connector,
        IKnowledgeEmbedder embedder,
        IIndexer index,
        IExtractor? extractor = null,
        IChunker? chunker = null,
        IDocumentArchive? archive = null,
        string? sourceId = null,
        IReadOnlyList<string>? acl = null,
        int documentConcurrency = 1,
        OffloadPolicy? offload = null,
        bool capture = false,
        ICaptureStore? captureStore = null)
    {
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _embedder = embedder ?? throw new ArgumentNullException(nameof(embedder));
        var resolvedSource = string.IsNullOrWhiteSpace(sourceId) ? connector.SourceId : sourceId;
        if (string.IsNullOrWhiteSpace(resolvedSource))
        {
            throw new ConfigException("connector must expose a non-empty SourceId, or pass sourceId");
        }
        if (documentConcurrency < 1)
        {
            throw new ConfigException("documentConcurrency must be >= 1");
        }
        ArgumentNullException.ThrowIfNull(index);
        SourceId = resolvedSource;
        _extractor = extractor ?? new AutoExtractor();
        _chunker = chunker ?? new AutoChunker();
        _index = index;
        _archive = archive;
        _acl = acl is { Count: > 0 } ? acl.ToArray() : null;
        _documentConcurrency = documentConcurrency;
        _offload = offload is not null ? offload : OffloadPolicy.Default;
        _capture = capture || captureStore is not null;
        _captureStore = captureStore;
        _ingestion = new KnowledgeIngestion(
            SourceId, _connector, _extractor, _chunker, _embedder, _index, _archive, _acl,
            _offload, _documentConcurrency, _capture, _captureStore);
        _retrieval = new RetrievalQueryService(_index, _embedder, SourceId);
    }

    /// <summary>Source id used for stored points and incremental state.</summary>
    public string SourceId { get; }

    /// <summary>Connector feeding this pipeline.</summary>
    public IConnector Connector => _connector;

    /// <summary>Indexer receiving points.</summary>
    public IIndexer Index => _index;

    /// <summary>Embedder used for ingestion and query.</summary>
    public IKnowledgeEmbedder Embedder => _embedder;

    /// <summary>Extractor used to turn raw documents into canonical documents.</summary>
    public IExtractor Extractor => _extractor;

    /// <summary>True when extracted documents carry <see cref="SourceCapture"/> metadata.</summary>
    public bool CaptureEnabled => _capture;

    /// <summary>Optional content-addressed archive for raw source bytes.</summary>
    public ICaptureStore? CaptureStore => _captureStore;

    /// <summary>Fingerprint of transformation settings (not content).</summary>
    public string Signature()
    {
        var payload = new Dictionary<string, object?>
        {
            ["source_id"] = SourceId,
            ["extractor"] = ComponentSignature(_extractor),
            ["chunker"] = _chunker.Signature,
            ["embedder"] = _embedder.Signature,
            ["index"] = IndexSignature(),
            ["acl"] = _acl,
        };
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private string IndexSignature() => _index switch
    {
        QdrantIndex qdrant => qdrant.Signature,
        ChromaIndex chroma => chroma.Signature,
        _ => ComponentSignature(_index),
    };

    private static string ComponentSignature(object component)
    {
        var type = component.GetType();
        return $"{type.FullName}@{type.Assembly.GetName().Version}";
    }

    /// <summary>Runs one ingestion pass, optionally incrementally with a doc store.</summary>
    public ValueTask<IngestReport> RunAsync(
        bool incremental = false,
        string? statePath = null,
        IDocStore? docStore = null,
        DocumentErrorMode onError = DocumentErrorMode.FailFast,
        Action<IngestProgress>? onProgress = null,
        int? batchSize = null,
        CancellationToken cancellationToken = default) =>
        _ingestion.RunAsync(Signature(), incremental, statePath, docStore, onError, onProgress, batchSize,
            cancellationToken);

    /// <summary>Synchronously runs one ingestion pass; prefer <see cref="RunAsync"/> in async code.</summary>
    public IngestReport Run(
        bool incremental = false,
        string? statePath = null,
        IDocStore? docStore = null,
        DocumentErrorMode onError = DocumentErrorMode.FailFast,
        Action<IngestProgress>? onProgress = null,
        int? batchSize = null) =>
        RunAsync(incremental, statePath, docStore, onError, onProgress, batchSize)
            .AsTask().GetAwaiter().GetResult();

    /// <summary>Retrieves the closest chunks to query text, optionally hybrid, filtered, MMR and reranked.</summary>
    public ValueTask<IReadOnlyList<SearchHit>> QueryAsync(
        string text,
        int topK = 5,
        IReadOnlyDictionary<string, string>? filters = null,
        bool hybrid = false,
        IReadOnlyList<string>? principals = null,
        double? minScore = null,
        KnowledgeReranker? rerank = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        IKnowledgeEmbedder? embedder = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default) =>
        _retrieval.QueryAsync(text, topK, filters, hybrid, principals, minScore, rerank, maxPerDocument, mmr,
            embedder, sourceId, cancellationToken);

    /// <summary>Retrieves chunks for an already-computed query vector.</summary>
    public ValueTask<IReadOnlyList<SearchHit>> QueryByVectorAsync(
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
        IKnowledgeEmbedder? embedder = null,
        string? sourceId = null,
        CancellationToken cancellationToken = default) =>
        _retrieval.QueryByVectorAsync(vector, queryText, topK, filters, hybrid, principals, minScore, rerank,
            maxPerDocument, mmr, embedder, sourceId, cancellationToken);

    /// <summary>Synchronously retrieves chunks for query text; prefer <see cref="QueryAsync"/> in async code.</summary>
    public IReadOnlyList<SearchHit> Query(
        string text,
        int topK = 5,
        IReadOnlyDictionary<string, string>? filters = null,
        bool hybrid = false,
        IReadOnlyList<string>? principals = null,
        double? minScore = null,
        KnowledgeReranker? rerank = null,
        int? maxPerDocument = null,
        MMR? mmr = null,
        IKnowledgeEmbedder? embedder = null,
        string? sourceId = null) =>
        QueryAsync(text, topK, filters, hybrid, principals, minScore, rerank, maxPerDocument, mmr,
            embedder, sourceId).AsTask().GetAwaiter().GetResult();

    /// <summary>Synchronously retrieves chunks for an already-computed vector; prefer <see cref="QueryByVectorAsync"/>.</summary>
    public IReadOnlyList<SearchHit> QueryByVector(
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
        IKnowledgeEmbedder? embedder = null,
        string? sourceId = null) =>
        QueryByVectorAsync(vector, queryText, topK, filters, hybrid, principals, minScore, rerank,
            maxPerDocument, mmr, embedder, sourceId).AsTask().GetAwaiter().GetResult();
}
