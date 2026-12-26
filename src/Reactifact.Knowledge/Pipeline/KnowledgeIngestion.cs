using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Reactifact.Knowledge;

/// <summary>
/// Runs one ingestion pass: fetch/plan changes, process batches, reconcile the
/// index/archive, commit incremental state and record run history.
/// </summary>
internal sealed class KnowledgeIngestion
{
    private readonly string _sourceId;
    private readonly IConnector _connector;
    private readonly IKnowledgeEmbedder _embedder;
    private readonly IIndexer _index;
    private readonly IDocumentArchive? _archive;
    private readonly int _documentConcurrency;
    private readonly IngestionPlanner _planner;
    private readonly DocumentProcessor _processor;

    public KnowledgeIngestion(
        string sourceId,
        IConnector connector,
        IExtractor extractor,
        IChunker chunker,
        IKnowledgeEmbedder embedder,
        IIndexer index,
        IDocumentArchive? archive,
        IReadOnlyList<string>? acl,
        OffloadPolicy offload,
        int documentConcurrency,
        bool capture,
        ICaptureStore? captureStore)
    {
        _sourceId = sourceId;
        _connector = connector;
        _embedder = embedder;
        _index = index;
        _archive = archive;
        _documentConcurrency = documentConcurrency;
        _planner = new IngestionPlanner(connector, sourceId, acl);
        _processor = new DocumentProcessor(
            sourceId, extractor, chunker, embedder, index, archive, offload, documentConcurrency, capture, captureStore);
    }

    public async ValueTask<IngestReport> RunAsync(
        string signature,
        bool incremental,
        string? statePath,
        IDocStore? docStore,
        DocumentErrorMode onError,
        Action<IngestProgress>? onProgress,
        int? batchSize,
        CancellationToken cancellationToken)
    {
        if (batchSize is < 1)
        {
            throw new ConfigException("batchSize must be >= 1");
        }
        var logger = ReactifactLog.CreateLogger("Reactifact.Knowledge.Pipeline");
        var store = docStore ?? (incremental
            ? await JsonDocStore.OpenAsync(statePath ?? JsonDocStore.DefaultPath(), cancellationToken)
                .ConfigureAwait(false)
            : null);
        var started = Stopwatch.StartNew();
        logger.LogInformation(
            "knowledge ingest started source={SourceId} incremental={Incremental} batch_size={BatchSize} concurrency={Concurrency}",
            _sourceId, incremental, batchSize, _documentConcurrency);
        void Progress(string stage, string? uri = null, int documents = 0, int chunks = 0, int failed = 0)
        {
            logger.LogDebug(
                "knowledge stage={Stage} source={SourceId} uri={Uri} documents={Documents} chunks={Chunks} failed={Failed}",
                stage, _sourceId, uri, documents, chunks, failed);
            onProgress?.Invoke(new IngestProgress
            {
                SourceId = _sourceId,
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
            var state = new KnowledgeIngestionState(_sourceId, store, signature);
            await _planner.FetchAsync(state, batchSize, cancellationToken).ConfigureAwait(false);
            Progress("fetch", documents: state.Documents);
            if (batchSize is { } size)
            {
                await ProcessBatchesAsync(state, size, onError, onProgress, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _processor.ProcessBatchAsync(state.Artifacts, state, onError, onProgress, cancellationToken)
                    .ConfigureAwait(false);
            }
            Progress("extract", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            if (!(state.Failed > 0 && store is null))
            {
                await _index.ReconcileAsync(_sourceId, state.Current, cancellationToken).ConfigureAwait(false);
                if (_archive is not null)
                {
                    await _archive.ReconcileAsync(_sourceId, state.Current.Keys.ToHashSet(StringComparer.Ordinal),
                        cancellationToken).ConfigureAwait(false);
                }
                Progress("reconcile", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            }
            if (store is not null)
            {
                state.Deleted = await store.CommitAsync(_sourceId, signature, state.Entries, cancellationToken)
                    .ConfigureAwait(false);
                await store.SaveAsync(cancellationToken).ConfigureAwait(false);
            }
            state.DurationMs = started.Elapsed.TotalMilliseconds;
            var cacheHitsAfter = (_embedder as CachingEmbedder)?.CacheHits ?? 0;
            var cacheMissesAfter = (_embedder as CachingEmbedder)?.CacheMisses ?? 0;
            var report = state.ToReport(cacheHitsAfter - cacheHitsBefore, cacheMissesAfter - cacheMissesBefore);
            if (store is not null)
            {
                await store.RecordRunAsync(_sourceId, new RunRecord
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
                }, cancellationToken).ConfigureAwait(false);
            }
            Progress("done", documents: state.Documents, chunks: state.Indexed, failed: state.Failed);
            if (report.DocumentsFailed > 0)
            {
                logger.LogWarning(
                    "knowledge ingest completed with failures source={SourceId} status={Status} documents={Documents} chunks={Chunks} changed={Changed} skipped={Skipped} deleted={Deleted} failed={Failed} duration_ms={DurationMs}",
                    _sourceId, report.Status, report.DocumentsIngested, report.ChunksIndexed, report.DocumentsChanged,
                    report.DocumentsSkipped, report.DocumentsDeleted, report.DocumentsFailed, report.DurationMs);
            }
            else
            {
                logger.LogInformation(
                    "knowledge ingest completed source={SourceId} status={Status} documents={Documents} chunks={Chunks} changed={Changed} skipped={Skipped} deleted={Deleted} failed={Failed} cache_hits={CacheHits} cache_misses={CacheMisses} duration_ms={DurationMs}",
                    _sourceId, report.Status, report.DocumentsIngested, report.ChunksIndexed, report.DocumentsChanged,
                    report.DocumentsSkipped, report.DocumentsDeleted, report.DocumentsFailed, report.EmbedCacheHits,
                    report.EmbedCacheMisses, report.DurationMs);
            }
            return report;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not IngestCancelledException)
        {
            logger.LogError(ex, "knowledge ingest failed source={SourceId}", _sourceId);
            if (store is not null)
            {
                await store.RecordRunAsync(_sourceId, new RunRecord
                {
                    At = DateTimeOffset.UtcNow.ToString("O"),
                    Ok = false,
                    Error = ex.Message,
                    DurationSeconds = started.Elapsed.TotalSeconds,
                }, cancellationToken).ConfigureAwait(false);
            }
            throw;
        }
    }

    private async Task ProcessBatchesAsync(
        KnowledgeIngestionState state,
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
                var count = Math.Min(batchSize, wanted.Length - start);
                var batchUris = new HashSet<string>(count, StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    batchUris.Add(wanted[start + i]);
                }
                var artifacts = _planner.WithAcl(
                    await _planner.FetchListingAsync(listing, batchUris, cancellationToken).ConfigureAwait(false));
                await _processor.ProcessBatchAsync(artifacts, state, onError, onProgress, cancellationToken)
                    .ConfigureAwait(false);
            }
            return;
        }
        var all = state.Artifacts;
        for (var start = 0; start < all.Count; start += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(batchSize, all.Count - start);
            var batch = new RawDocument[count];
            for (var i = 0; i < count; i++)
            {
                batch[i] = all[start + i];
            }
            await _processor.ProcessBatchAsync(batch, state, onError, onProgress, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
