namespace Reactifact;

/// <summary>
/// Reproducible fingerprints over context state (artifacts + relations +
/// version). Timestamps are excluded so a deterministic re-run hashes the same.
/// </summary>
public static class ContextHashing
{
    /// <summary>Returns the canonical content hash of an artifact payload.</summary>
    public static string ArtifactHash(IArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return Hashing.ContentHash(artifact.Data);
    }

    /// <summary>Returns the canonical content hash of any value.</summary>
    public static string DataHash(object? value) => Hashing.ContentHash(value);

    /// <summary>Returns the SHA-256 fingerprint of the context state.</summary>
    public static string ContextHash(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var artifacts = context.ListAll()
            .OrderBy(a => a.Id, StringComparer.Ordinal)
            .Select(a => new Dictionary<string, object?>
            {
                ["id"] = a.Id,
                ["type"] = a.TypeId,
                ["version"] = a.Version,
                ["sha256"] = ArtifactHash(a),
            })
            .ToArray();
        var relations = context.Relations()
            .OrderBy(r => r.SourceId, StringComparer.Ordinal)
            .ThenBy(r => r.RelationName, StringComparer.Ordinal)
            .ThenBy(r => r.TargetId, StringComparer.Ordinal)
            .Select(r => new object?[] { r.SourceId, r.RelationName, r.TargetId })
            .ToArray();
        var payload = new Dictionary<string, object?>
        {
            ["version"] = context.Version,
            ["artifacts"] = artifacts,
            ["relations"] = relations,
        };
        return Hashing.ContentHash(payload);
    }
}
