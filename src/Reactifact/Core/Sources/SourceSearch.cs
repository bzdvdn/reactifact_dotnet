namespace Reactifact;

/// <summary>Fan-out over all configured sources and stable ref ids.</summary>
public static class SourceSearch
{
    /// <summary>Queries every registered source, scopes refs to an owner and returns ranked refs.</summary>
    public static async ValueTask<IReadOnlyList<SourceRef>> SearchAsync(
        RuntimeResources resources,
        string query,
        string ownerId,
        int limit = 5,
        string? queryId = null,
        IReadOnlyDictionary<string, object?>? extraMetadata = null,
        Action<string>? onStart = null,
        Action<string, int>? onCount = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "limit must be >= 1");
        }
        var refs = new List<SourceRef>();
        foreach (var source in resources.Sources)
        {
            onStart?.Invoke(source.SourceId);
            var found = await source.SearchAsync(query, limit, cancellationToken).ConfigureAwait(false);
            onCount?.Invoke(source.SourceId, found.Count);
            refs.AddRange(found);
        }
        var scoped = new List<SourceRef>();
        foreach (var reference in refs.OrderByDescending(item => item.Score ?? 0.0).Take(limit))
        {
            var metadata = new Dictionary<string, object?>(reference.Metadata)
            {
                ["owner_id"] = ownerId,
            };
            if (extraMetadata is not null)
            {
                foreach (var pair in extraMetadata)
                {
                    metadata[pair.Key] = pair.Value;
                }
            }
            scoped.Add(reference with { Metadata = metadata, QueryId = queryId ?? ownerId });
        }
        return scoped;
    }

    /// <summary>Stable artifact id for a scoped reference.</summary>
    public static string SourceRefId(SourceRef reference, string ownerId)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return $"ref:{reference.StableId()}:{ownerId}";
    }
}
