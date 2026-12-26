namespace Reactifact.Knowledge;

/// <summary>
/// Fetches source documents and computes the incremental change set for an
/// ingestion pass: listing fingerprints, content hashes, ACL metadata and
/// wanted URIs.
/// </summary>
internal sealed class IngestionPlanner(IConnector connector, string sourceId, IReadOnlyList<string>? acl)
{
    public IReadOnlyList<RawDocument> WithAcl(IReadOnlyList<RawDocument> artifacts)
    {
        if (acl is not { Count: > 0 })
        {
            return artifacts;
        }
        return artifacts.Select(artifact =>
        {
            if (artifact.Metadata.ContainsKey("acl"))
            {
                return artifact;
            }
            var metadata = new Dictionary<string, object?>(artifact.Metadata) { ["acl"] = acl };
            return artifact with { Metadata = metadata };
        }).ToArray();
    }

    public async ValueTask FetchAsync(
        KnowledgeIngestionState state,
        int? batchSize,
        CancellationToken cancellationToken)
    {
        var store = state.Store;
        if (store is not null && connector is IListingConnector listing)
        {
            IReadOnlyList<DocumentMeta> metas;
            try
            {
                metas = await listing.ListDocumentsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not SourceException and not OperationCanceledException)
            {
                throw new PipelineException($"connector '{sourceId}' failed: {ex.Message}", ex);
            }
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var meta in metas)
            {
                state.Documents++;
                var stored = await store.EntryAsync(sourceId, state.Signature, meta.Uri, cancellationToken)
                    .ConfigureAwait(false);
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
            fetched = await connector.FetchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not SourceException and not OperationCanceledException)
        {
            throw new PipelineException($"connector '{sourceId}' failed: {ex.Message}", ex);
        }
        var withAcl = WithAcl(fetched);
        var changed = new List<RawDocument>();
        foreach (var artifact in withAcl)
        {
            var hash = ContentHash.Of(artifact);
            state.Documents++;
            var stored = store is null
                ? null
                : await store.EntryAsync(sourceId, state.Signature, artifact.Uri, cancellationToken)
                    .ConfigureAwait(false);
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

    public async ValueTask<IReadOnlyList<RawDocument>> FetchListingAsync(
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
            throw new PipelineException($"connector '{sourceId}' failed: {ex.Message}", ex);
        }
    }
}
