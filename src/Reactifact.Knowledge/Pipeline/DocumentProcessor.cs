using Microsoft.Extensions.Logging;
using System.Reflection;
using System.Text.Json;

namespace Reactifact.Knowledge;

/// <summary>
/// Processes a batch of raw documents: bounded-concurrency extraction/chunking,
/// optional capture receipts, archiving, embedding and index upsert, with
/// fail-fast or isolate-document error handling.
/// </summary>
internal sealed class DocumentProcessor(
    string sourceId,
    IExtractor extractor,
    IChunker chunker,
    IKnowledgeEmbedder embedder,
    IIndexer index,
    IDocumentArchive? archive,
    OffloadPolicy offload,
    int documentConcurrency,
    bool capture,
    ICaptureStore? captureStore)
{
    public async Task ProcessBatchAsync(
        IReadOnlyList<RawDocument> artifacts,
        KnowledgeIngestionState state,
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
        using var semaphore = new SemaphoreSlim(documentConcurrency, documentConcurrency);
        var prep = artifacts.Select(artifact =>
        {
            var hash = ContentHash.Of(artifact);
            var stored = state.Store?.Entry(sourceId, state.Signature, artifact.Uri);
            return (Artifact: artifact, Hash: hash, Stored: stored);
        }).ToArray();

        async Task<DocumentOutcome> ProcessOneAsync(RawDocument artifact, string hash, DocEntry? stored)
        {
            var acquired = false;
            try
            {
                await semaphore.WaitAsync(linked.Token).ConfigureAwait(false);
                acquired = true;
                var document = await offload.RunAsync(
                    offload.Parsers, token => extractor.ExtractAsync(artifact, token), linked.Token).ConfigureAwait(false);
                if (capture)
                {
                    var listed = state.Metas.TryGetValue(artifact.Uri, out var meta) ? meta : null;
                    var documentCapture = BuildDocumentCapture(artifact, listed, CaptureStatus.Ok);
                    if (captureStore is not null)
                    {
                        await captureStore.PutAsync(artifact.Data, linked.Token).ConfigureAwait(false);
                        documentCapture = documentCapture with { RawArchived = true };
                    }
                    var metadata = new Dictionary<string, object?>(document.Metadata, StringComparer.Ordinal)
                    {
                        ["capture"] = documentCapture,
                    };
                    document = document with { Metadata = metadata };
                }
                var chunks = await chunker.ChunkAsync(document, linked.Token).ConfigureAwait(false);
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
                if (archive is not null)
                {
                    await archive.PutAsync(sourceId, outcome.Document!, cancellationToken).ConfigureAwait(false);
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
                    SourceId = sourceId,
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
            vectors = await embedder.EmbedBatchAsync(pendingChunks.Select(item => item.Chunk).ToArray(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not IngestCancelledException)
        {
            throw new PipelineException($"embedding failed: {ex.Message}", ex);
        }
        if (index is IBatchIndexer batch)
        {
            await batch.UpsertBatchAsync(
                pendingChunks.Select((item, index) => (item.Chunk, vectors[index], item.Hash)).ToArray(),
                sourceId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            for (var i = 0; i < pendingChunks.Count; i++)
            {
                await index.UpsertAsync(pendingChunks[i].Chunk, vectors[i], sourceId, pendingChunks[i].Hash,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        onProgress?.Invoke(new IngestProgress
        {
            SourceId = sourceId,
            Stage = "index",
            Documents = state.Documents,
            Chunks = state.Indexed,
            Failed = state.Failed,
        });
    }

    private void RecordFailure(
        DocumentOutcome outcome,
        KnowledgeIngestionState state,
        DocumentErrorMode onError,
        Action<IngestProgress>? onProgress,
        ILogger logger)
    {
        _ = onError;
        var artifact = outcome.Artifact;
        state.Failed++;
        logger.LogWarning(outcome.Error,
            "knowledge document failed source={SourceId} uri={Uri} stage={Stage}",
            sourceId, artifact.Uri, "extract");
        var listed = state.Metas.TryGetValue(artifact.Uri, out var meta) ? meta : null;
        var failedCapture = capture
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
            SourceId = sourceId,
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
            Id = extractor.GetType().Name,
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
            sourceId: sourceId,
            locator: artifact.Uri,
            resolution: resolution,
            extractor: identity,
            status: status,
            error: error,
            retrieval: new Dictionary<string, object?>
            {
                ["source_id"] = sourceId,
                ["uri"] = artifact.Uri,
                ["step_id"] = artifact.StepId,
            });
    }

    private string ExtractorSignature()
    {
        var type = extractor.GetType();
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
                attributes[property.Name] = property.GetValue(extractor);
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
}
