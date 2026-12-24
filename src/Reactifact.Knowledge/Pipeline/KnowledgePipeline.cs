using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Reflection;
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

    /// <summary>Creates a pipeline from explicit collaborators.</summary>
    public KnowledgePipeline(
        IConnector connector,
        IKnowledgeEmbedder embedder,
        IExtractor? extractor = null,
        IChunker? chunker = null,
        IIndexer? index = null,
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
        SourceId = resolvedSource;
        _extractor = extractor ?? new AutoExtractor();
        _chunker = chunker ?? new AutoChunker();
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _archive = archive;
        _acl = acl is { Count: > 0 } ? acl.ToArray() : null;
        _documentConcurrency = documentConcurrency;
        _offload = offload ?? OffloadPolicy.Default;
        _capture = capture || captureStore is not null;
        _captureStore = captureStore;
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
            ["extractor"] = _extractor.GetType().Name,
            ["chunker"] = _chunker.Signature,
            ["embedder"] = _embedder.Signature,
            ["index"] = _index.GetType().Name,
            ["acl"] = _acl,
        };
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Runs one ingestion pass, optionally incrementally with a doc store.</summary>
    public async ValueTask<IngestReport> RunAsync(
        bool incremental = false,
        string? statePath = null,
        IDocStore? docStore = null,
        DocumentErrorMode onError = DocumentErrorMode.FailFast,
        Action<IngestProgress>? onProgress = null,
        int? batchSize = null,
        CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1)
        {
            throw new ConfigException("batchSize must be >= 1");
        }
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Pipeline");
        var store = docStore ?? (incremental ? new JsonDocStore(statePath ?? JsonDocStore.DefaultPath()) : null);
        var started = Stopwatch.StartNew();
        logger.LogInformation(
            "knowledge ingest started source={SourceId} incremental={Incremental} batch_size={BatchSize} concurrency={Concurrency}",
            SourceId, incremental, batchSize, _documentConcurrency);
        var signature = Signature();
        void Progress(string stage, string? uri = null, int documents = 0, int chunks = 0, int failed = 0)
        {
            logger.LogDebug(
                "knowledge stage={Stage} source={SourceId} uri={Uri} documents={Documents} chunks={Chunks} failed={Failed}",
                stage, SourceId, uri, documents, chunks, failed);
            onProgress?.Invoke(new IngestProgress
            {
                SourceId = SourceId,
                Stage = stage,
                Uri = uri,
                Documents = documents,
                Chunks = chunks,
                Failed = failed,
            });
        }
        var cacheHitsBefore = (_embedder as CachingEmbedder)?.CacheHits ?? 0;
        var cacheMissesBefore = (_embedder as CachingEmbedder)?.CacheMisses ?? 0;
        try
        {
            Progress("start");
            var state = new RunState(SourceId, store, signature);
            await FetchAsync(state, batchSize, cancellationToken).ConfigureAwait(false);
            Progress("fetch", documents: state.Documents);
            if (batchSize is { } size)
            {
                await ProcessBatchesAsync(state, size, onError, onProgress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await ProcessBatchAsync(state.Artifacts, state, onError, onProgress, cancellationToken)
                    .ConfigureAwait(false);
            }
            Progress("extract", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            if (!(state.Failed > 0 && store is null))
            {
                await _index.ReconcileAsync(SourceId, state.Current, cancellationToken).ConfigureAwait(false);
                if (_archive is not null)
                {
                    await _archive.ReconcileAsync(SourceId, state.Current.Keys.ToHashSet(StringComparer.Ordinal),
                        cancellationToken).ConfigureAwait(false);
                }
                Progress("reconcile", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            }
            if (store is not null)
            {
                state.Deleted = store.Commit(SourceId, signature, state.Entries);
                store.Save();
            }
            state.DurationMs = started.Elapsed.TotalMilliseconds;
            var cacheHitsAfter = (_embedder as CachingEmbedder)?.CacheHits ?? 0;
            var cacheMissesAfter = (_embedder as CachingEmbedder)?.CacheMisses ?? 0;
            var report = state.ToReport(cacheHitsAfter - cacheHitsBefore, cacheMissesAfter - cacheMissesBefore);
            if (store is not null)
            {
                store.RecordRun(SourceId, new RunRecord
                {
                    At = DateTimeOffset.UtcNow.ToString("O"),
                    Ok = true,
                    DurationSeconds = state.DurationMs / 1000.0,
                    Documents = report.DocumentsIngested,
                    Chunks = report.ChunksIndexed,
                    Changed = report.DocumentsChanged,
                    Skipped = report.DocumentsSkipped,
                    Deleted = report.DocumentsDeleted,
                    EmbedCacheHits = report.EmbedCacheHits,
                    EmbedCacheMisses = report.EmbedCacheMisses,
                });
            }
            Progress("done", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            if (report.DocumentsFailed > 0)
            {
                logger.LogWarning(
                    "knowledge ingest completed with failures source={SourceId} status={Status} documents={Documents} chunks={Chunks} changed={Changed} skipped={Skipped} deleted={Deleted} failed={Failed} duration_ms={DurationMs}",
                    SourceId, report.Status, report.DocumentsIngested, report.ChunksIndexed, report.DocumentsChanged,
                    report.DocumentsSkipped, report.DocumentsDeleted, report.DocumentsFailed, report.DurationMs);
            }
            else
            {
                logger.LogInformation(
                    "knowledge ingest completed source={SourceId} status={Status} documents={Documents} chunks={Chunks} changed={Changed} skipped={Skipped} deleted={Deleted} failed={Failed} cache_hits={CacheHits} cache_misses={CacheMisses} duration_ms={DurationMs}",
                    SourceId, report.Status, report.DocumentsIngested, report.ChunksIndexed, report.DocumentsChanged,
                    report.DocumentsSkipped, report.DocumentsDeleted, report.DocumentsFailed, report.EmbedCacheHits,
                    report.EmbedCacheMisses, report.DurationMs);
            }
            return report;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not IngestCancelledException)
        {
            logger.LogError(ex, "knowledge ingest failed source={SourceId}", SourceId);
            if (store is not null)
            {
                store.RecordRun(SourceId, new RunRecord
                {
                    At = DateTimeOffset.UtcNow.ToString("O"),
                    Ok = false,
                    Error = ex.Message,
                    DurationSeconds = started.Elapsed.TotalSeconds,
                });
            }
            throw;
        }
    }

    /// <summary>Retrieves the closest chunks to query text, optionally hybrid, filtered, MMR and reranked.</summary>
    public async ValueTask<IReadOnlyList<SearchHit>> QueryAsync(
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
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ConfigException("query text must not be empty");
        }
        ValidateQuery(topK, minScore, hybrid, maxPerDocument);
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Query");
        var watch = Stopwatch.StartNew();
        var queryEmbedder = embedder ?? _embedder;
        var chunk = new Chunk { Text = text, SourceUri = "knowledge:query" };
        var vector = await queryEmbedder.EmbedAsync(chunk, cancellationToken).ConfigureAwait(false);
        var hits = await QueryByVectorAsync(
            vector, text, topK, filters, hybrid, principals, minScore, rerank, maxPerDocument, mmr,
            queryEmbedder, sourceId, cancellationToken).ConfigureAwait(false);
        logger.LogDebug(
            "knowledge query completed source={SourceId} top_k={TopK} hybrid={Hybrid} hits={Hits} duration_ms={DurationMs}",
            sourceId ?? SourceId, topK, hybrid, hits.Count, watch.Elapsed.TotalMilliseconds);
        return hits;
    }

    /// <summary>Retrieves chunks for an already-computed query vector.</summary>
    public async ValueTask<IReadOnlyList<SearchHit>> QueryByVectorAsync(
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
        CancellationToken cancellationToken = default)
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
        var effectiveSource = sourceId ?? SourceId;
        var scope = new IndexQuery
        {
            TopK = topK * 4,
            Filters = filters,
            Principals = principals,
            SourceId = effectiveSource,
        };
        IReadOnlyList<SearchHit> hits;
        var index = _index;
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
            hits = dense.Select((hit, index) => hit with { DenseRank = index + 1, ScoreKind = "dense" }).ToArray();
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
            var activeEmbedder = embedder ?? _embedder;
            var vectors = await activeEmbedder.EmbedBatchAsync(
                hits.Select(hit => new Chunk { Text = hit.Text, SourceUri = hit.SourceUri }).ToArray(),
                cancellationToken).ConfigureAwait(false);
            hits = MmrSelector.Select(vector, hits, vectors, topK, mmr.Lambda);
        }
        if (rerank is not null)
        {
            var ranked = await rerank(queryText!, hits, topK, cancellationToken).ConfigureAwait(false);
            hits = ranked.Take(topK).Select((hit, index) => hit with { RerankRank = index + 1 }).ToArray();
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

    private async Task FetchAsync(RunState state, int? batchSize, CancellationToken cancellationToken)
    {
        var store = state.Store;
        if (store is not null && _connector is IListingConnector listing)
        {
            IReadOnlyList<DocumentMeta> metas;
            try
            {
                metas = await listing.ListDocumentsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not SourceException and not OperationCanceledException)
            {
                throw new PipelineException($"connector '{SourceId}' failed: {ex.Message}", ex);
            }
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var meta in metas)
            {
                state.Documents++;
                var stored = store.Entry(SourceId, state.Signature, meta.Uri);
                if (stored is not null &&
                    !string.IsNullOrEmpty(stored.Listing) &&
                    !string.IsNullOrEmpty(meta.Fingerprint) &&
                    string.Equals(stored.Listing, meta.Fingerprint, StringComparison.Ordinal))
                {
                    state.Skipped++;
                    state.Current[meta.Uri] = stored.Content;
                    state.Entries[meta.Uri] = stored;
                }
                else
                {
                    state.Changed++;
                    wanted.Add(meta.Uri);
                }
            }
            state.Metas = metas.ToDictionary(meta => meta.Uri, StringComparer.Ordinal);
            state.Wanted = wanted;
            state.Artifacts = batchSize is null && wanted.Count > 0
                ? WithAcl(await FetchListingAsync(listing, wanted, cancellationToken).ConfigureAwait(false))
                : [];
            return;
        }
        IReadOnlyList<RawDocument> fetched;
        try
        {
            fetched = await _connector.FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SourceException and not OperationCanceledException)
        {
            throw new PipelineException($"connector '{SourceId}' failed: {ex.Message}", ex);
        }
        var withAcl = WithAcl(fetched);
        var changed = new List<RawDocument>();
        foreach (var artifact in withAcl)
        {
            var hash = ContentHash.Of(artifact);
            state.Documents++;
            var stored = store?.Entry(SourceId, state.Signature, artifact.Uri);
            if (stored is not null && string.Equals(stored.Content, hash, StringComparison.Ordinal))
            {
                state.Skipped++;
                state.Current[artifact.Uri] = hash;
                state.Entries[artifact.Uri] = stored;
            }
            else
            {
                state.Changed++;
                changed.Add(artifact);
            }
        }
        state.Artifacts = changed;
    }

    private IReadOnlyList<RawDocument> WithAcl(IReadOnlyList<RawDocument> artifacts)
    {
        if (_acl is not { Count: > 0 })
        {
            return artifacts;
        }
        return artifacts.Select(artifact =>
        {
            if (artifact.Metadata.ContainsKey("acl"))
            {
                return artifact;
            }
            var metadata = new Dictionary<string, object?>(artifact.Metadata) { ["acl"] = _acl };
            return artifact with { Metadata = metadata };
        }).ToArray();
    }

    private async Task ProcessBatchesAsync(
        RunState state,
        int batchSize,
        DocumentErrorMode onError,
        Action<IngestProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        if (_connector is IListingConnector listing && state.Metas.Count > 0)
        {
            var wanted = state.Wanted.OrderBy(uri => uri, StringComparer.Ordinal).ToArray();
            for (var start = 0; start < wanted.Length; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batchUris = wanted.Skip(start).Take(batchSize).ToHashSet(StringComparer.Ordinal);
                var artifacts = WithAcl(await FetchListingAsync(listing, batchUris, cancellationToken).ConfigureAwait(false));
                await ProcessBatchAsync(artifacts, state, onError, onProgress, cancellationToken).ConfigureAwait(false);
            }
            return;
        }
        var all = state.Artifacts;
        for (var start = 0; start < all.Count; start += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessBatchAsync(all.Skip(start).Take(batchSize).ToArray(), state, onError, onProgress,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessBatchAsync(
        IReadOnlyList<RawDocument> artifacts,
        RunState state,
        DocumentErrorMode onError,
        Action<IngestProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Pipeline");
        if (artifacts.Count == 0)
        {
            return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var semaphore = new SemaphoreSlim(_documentConcurrency, _documentConcurrency);
        var prep = artifacts.Select(artifact =>
        {
            var hash = ContentHash.Of(artifact);
            var stored = state.Store?.Entry(SourceId, state.Signature, artifact.Uri);
            return (Artifact: artifact, Hash: hash, Stored: stored);
        }).ToArray();

        async Task<DocumentOutcome> ProcessOneAsync(RawDocument artifact, string hash, DocEntry? stored)
        {
            var acquired = false;
            try
            {
                await semaphore.WaitAsync(linked.Token).ConfigureAwait(false);
                acquired = true;
                var document = await _offload.RunAsync(
                    _offload.Parsers, token => _extractor.ExtractAsync(artifact, token), linked.Token).ConfigureAwait(false);
                if (_capture)
                {
                    var listed = state.Metas.TryGetValue(artifact.Uri, out var meta) ? meta : null;
                    var capture = BuildDocumentCapture(artifact, listed, CaptureStatus.Ok);
                    if (_captureStore is not null)
                    {
                        await _captureStore.PutAsync(artifact.Data, linked.Token).ConfigureAwait(false);
                        capture = capture with { RawArchived = true };
                    }
                    var metadata = new Dictionary<string, object?>(document.Metadata, StringComparer.Ordinal)
                    {
                        ["capture"] = capture,
                    };
                    document = document with { Metadata = metadata };
                }
                var chunks = await _chunker.ChunkAsync(document, linked.Token).ConfigureAwait(false);
                return new DocumentOutcome(artifact, hash, stored, document, chunks, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return new DocumentOutcome(artifact, hash, stored, null, [], new OperationCanceledException());
            }
            catch (Exception ex)
            {
                if (onError == DocumentErrorMode.FailFast)
                {
                    linked.Cancel();
                }
                return new DocumentOutcome(artifact, hash, stored, null, [], ex);
            }
            finally
            {
                if (acquired)
                {
                    semaphore.Release();
                }
            }
        }

        var outcomes = await Task.WhenAll(prep.Select(item => ProcessOneAsync(item.Artifact, item.Hash, item.Stored)))
            .ConfigureAwait(false);

        var pendingChunks = new List<(Chunk Chunk, string Hash)>();
        foreach (var outcome in outcomes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = outcome.Artifact;
            if (outcome.Error is not null)
            {
                if (outcome.Error is OperationCanceledException && linked.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    continue;
                }
                if (onError == DocumentErrorMode.FailFast)
                {
                    throw new PipelineException($"failed on artifact {artifact.Uri}: {outcome.Error.Message}", outcome.Error);
                }
                RecordFailure(outcome, state, onError, onProgress, logger);
                continue;
            }
            try
            {
                if (_archive is not null)
                {
                    await _archive.PutAsync(SourceId, outcome.Document!, cancellationToken).ConfigureAwait(false);
                }
                state.Current[artifact.Uri] = outcome.Hash;
                var listing = state.Metas.TryGetValue(artifact.Uri, out var meta) ? meta.Fingerprint : null;
                state.Entries[artifact.Uri] = new DocEntry(outcome.Hash, listing);
                foreach (var chunk in outcome.Chunks)
                {
                    var enrichedMetadata = new Dictionary<string, object?>(artifact.Metadata);
                    foreach (var pair in chunk.Metadata)
                    {
                        enrichedMetadata[pair.Key] = pair.Value;
                    }
                    pendingChunks.Add((chunk with { Metadata = enrichedMetadata }, outcome.Hash));
                    state.Indexed++;
                }
                onProgress?.Invoke(new IngestProgress
                {
                    SourceId = SourceId,
                    Stage = "document",
                    Uri = artifact.Uri,
                    Documents = state.Documents,
                    Chunks = state.Indexed,
                    Failed = state.Failed,
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (onError == DocumentErrorMode.FailFast)
                {
                    throw new PipelineException($"failed on artifact {artifact.Uri}: {ex.Message}", ex);
                }
                RecordFailure(outcome with { Error = ex }, state, onError, onProgress, logger);
            }
        }
        if (pendingChunks.Count == 0)
        {
            return;
        }
        IReadOnlyList<IReadOnlyList<float>> vectors;
        try
        {
            vectors = await _embedder.EmbedBatchAsync(pendingChunks.Select(item => item.Chunk).ToArray(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not IngestCancelledException)
        {
            throw new PipelineException($"embedding failed: {ex.Message}", ex);
        }
        if (_index is IBatchIndexer batch)
        {
            await batch.UpsertBatchAsync(
                pendingChunks.Select((item, index) => (item.Chunk, vectors[index], item.Hash)).ToArray(),
                SourceId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            for (var index = 0; index < pendingChunks.Count; index++)
            {
                await _index.UpsertAsync(pendingChunks[index].Chunk, vectors[index], SourceId, pendingChunks[index].Hash,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        onProgress?.Invoke(new IngestProgress
        {
            SourceId = SourceId,
            Stage = "index",
            Documents = state.Documents,
            Chunks = state.Indexed,
            Failed = state.Failed,
        });
    }

    private void RecordFailure(
        DocumentOutcome outcome,
        RunState state,
        DocumentErrorMode onError,
        Action<IngestProgress>? onProgress,
        ILogger logger)
    {
        _ = onError;
        var artifact = outcome.Artifact;
        state.Failed++;
        logger.LogWarning(outcome.Error,
            "knowledge document failed source={SourceId} uri={Uri} stage={Stage}",
            SourceId, artifact.Uri, "extract");
        var listed = state.Metas.TryGetValue(artifact.Uri, out var meta) ? meta : null;
        var failedCapture = _capture
            ? BuildDocumentCapture(
                artifact,
                listed,
                CaptureStatus.Failed,
                $"{outcome.Error?.GetType().Name}: {outcome.Error?.Message}")
            : null;
        state.Failures.Add(new IngestFailure
        {
            Uri = artifact.Uri,
            Stage = "extract",
            Error = outcome.Error?.Message ?? "",
            Capture = failedCapture,
        });
        if (outcome.Stored is not null)
        {
            state.Current[artifact.Uri] = outcome.Stored.Content;
            state.Entries[artifact.Uri] = outcome.Stored;
        }
        else
        {
            state.Current.Remove(artifact.Uri);
        }
        onProgress?.Invoke(new IngestProgress
        {
            SourceId = SourceId,
            Stage = "failed",
            Uri = artifact.Uri,
            Documents = state.Documents,
            Chunks = state.Indexed,
            Failed = state.Failed,
        });
    }

    private SourceCapture BuildDocumentCapture(
        RawDocument artifact,
        DocumentMeta? listed,
        CaptureStatus status,
        string error = "")
    {
        var revision = listed?.Fingerprint ?? "";
        if (string.IsNullOrEmpty(revision))
        {
            foreach (var key in new[] { "source_revision", "etag", "version" })
            {
                if (!artifact.Metadata.TryGetValue(key, out var value) || value is null)
                {
                    continue;
                }
                var text = value switch
                {
                    string stringValue => stringValue,
                    JsonElement { ValueKind: JsonValueKind.String } element => element.GetString() ?? "",
                    _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
                };
                if (!string.IsNullOrEmpty(text))
                {
                    revision = text;
                    break;
                }
            }
        }
        var identity = new ExtractorIdentity
        {
            Id = _extractor.GetType().Name,
            Version = Capture.PackageVersion(),
            ConfigSha256 = Hashing.ContentHash(new Dictionary<string, object?>
            {
                ["extractor"] = ExtractorSignature(),
            }),
        };
        var resolution = status == CaptureStatus.Ok
            ? new ResolvedSource
            {
                Content = artifact.Data,
                Raw = artifact.Data,
                ContentType = artifact.ContentType,
                SourceRevision = revision,
                Complete = true,
            }
            : null;
        return Capture.Build(
            sourceId: SourceId,
            locator: artifact.Uri,
            resolution: resolution,
            extractor: identity,
            status: status,
            error: error,
            retrieval: new Dictionary<string, object?>
            {
                ["source_id"] = SourceId,
                ["uri"] = artifact.Uri,
                ["step_id"] = artifact.StepId,
            });
    }

    private string ExtractorSignature()
    {
        var type = _extractor.GetType();
        var attributes = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }
            var propertyType = property.PropertyType;
            if (propertyType != typeof(string) && propertyType != typeof(int) &&
                propertyType != typeof(long) && propertyType != typeof(double) &&
                propertyType != typeof(float) && propertyType != typeof(bool) &&
                Nullable.GetUnderlyingType(propertyType) is null)
            {
                continue;
            }
            try
            {
                attributes[property.Name] = property.GetValue(_extractor);
            }
            catch (Exception ex) when (ex is TargetInvocationException or MethodAccessException)
            {
                // A throwing property is omitted from the best-effort signature.
            }
        }
        return $"{type.FullName ?? type.Name}:{CanonicalJson.Serialize(attributes)}";
    }

    private sealed record DocumentOutcome(
        RawDocument Artifact,
        string Hash,
        DocEntry? Stored,
        Document? Document,
        IReadOnlyList<Chunk> Chunks,
        Exception? Error);

    private async ValueTask<IReadOnlyList<RawDocument>> FetchListingAsync(
        IListingConnector listing,
        IReadOnlySet<string> uris,
        CancellationToken cancellationToken)
    {
        try
        {
            return await listing.FetchAsync(uris, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SourceException and not OperationCanceledException)
        {
            throw new PipelineException($"connector '{SourceId}' failed: {ex.Message}", ex);
        }
    }

    private sealed class RunState
    {
        public RunState(string sourceId, IDocStore? store, string signature)
        {
            SourceId = sourceId;
            Store = store;
            Signature = signature;
        }

        public string SourceId { get; }
        public IDocStore? Store { get; }
        public string Signature { get; }
        public int Documents { get; set; }
        public int Indexed { get; set; }
        public int Changed { get; set; }
        public int Skipped { get; set; }
        public int Deleted { get; set; }
        public int Failed { get; set; }
        public double DurationMs { get; set; }
        public List<IngestFailure> Failures { get; } = [];
        public Dictionary<string, string> Current { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DocEntry> Entries { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DocumentMeta> Metas { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> Wanted { get; set; } = new(StringComparer.Ordinal);
        public IReadOnlyList<RawDocument> Artifacts { get; set; } = [];

        public IngestReport ToReport(int cacheHits, int cacheMisses) => new()
        {
            SourceId = SourceId,
            DocumentsIngested = Documents,
            ChunksIndexed = Indexed,
            DocumentsChanged = Changed,
            DocumentsSkipped = Skipped,
            DocumentsDeleted = Deleted,
            DocumentsFailed = Failed,
            Failures = Failures.ToArray(),
            DurationMs = DurationMs,
            EmbedCacheHits = cacheHits,
            EmbedCacheMisses = cacheMisses,
        };
    }
}
