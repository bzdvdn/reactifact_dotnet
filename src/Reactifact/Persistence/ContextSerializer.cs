using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>
/// Converts a <see cref="Context"/> to and from a validated JSON snapshot.
/// Payload types are resolved through <see cref="ArtifactTypes"/>; register
/// custom payload types with <see cref="ArtifactTypes.Register{T}"/> before
/// restoring a snapshot in a new process.
/// </summary>
public static class ContextSerializer
{
    /// <summary>Builds a serializable snapshot of the context.</summary>
    public static ContextSnapshot ToSnapshot(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ContextSnapshot
        {
            Version = context.Version,
            BaseVersion = context.BaseVersion,
            Artifacts = context.ListAll().Select(ToSnapshot).ToArray(),
            Deleted = context.DeletedSnapshots.Values
                .OrderBy(artifact => artifact.Id, StringComparer.Ordinal)
                .Select(ToSnapshot)
                .ToArray(),
            Versions = context.VersionsById
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SelectMany(pair => pair.Value.Select(ToSnapshot))
                .ToArray(),
            Relations = context.Relations(),
            Events = context.PendingEvents.Select(evt => new EventSnapshot
            {
                Type = evt.Type,
                ArtifactType = ArtifactTypes.IdOf(evt.ArtifactType),
                ArtifactId = evt.ArtifactId,
            }).ToArray(),
            Commits = context.Commits,
        };
    }

    /// <summary>Restores a context from a snapshot, validating hashes and types.</summary>
    /// <exception cref="ContextSerializationException">The snapshot is inconsistent, uses an unknown type or has a tampered payload.</exception>
    public static Context FromSnapshot(ContextSnapshot snapshot, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Version < 0)
        {
            throw new ContextSerializationException($"snapshot version {snapshot.Version} is negative");
        }
        if (snapshot.BaseVersion < 0 || snapshot.BaseVersion > snapshot.Version)
        {
            throw new ContextSerializationException(
                $"snapshot base version {snapshot.BaseVersion} is outside 0..{snapshot.Version}");
        }
        if (snapshot.BaseVersion + snapshot.Commits.Count != snapshot.Version)
        {
            throw new ContextSerializationException(
                $"snapshot version {snapshot.Version} does not match base version " +
                $"{snapshot.BaseVersion} + {snapshot.Commits.Count} commits");
        }

        var artifacts = snapshot.Artifacts.Select(RestoreArtifact).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in artifacts)
        {
            if (!ids.Add(artifact.Id))
            {
                throw new ContextSerializationException($"duplicate artifact id '{artifact.Id}'");
            }
        }

        var deleted = new Dictionary<string, IArtifact>(StringComparer.Ordinal);
        foreach (var item in snapshot.Deleted)
        {
            var artifact = RestoreArtifact(item);
            if (!deleted.TryAdd(artifact.Id, artifact))
            {
                throw new ContextSerializationException($"duplicate deleted artifact id '{artifact.Id}'");
            }
        }

        var versions = new Dictionary<string, List<ArtifactVersion>>(StringComparer.Ordinal);
        foreach (var item in snapshot.Versions)
        {
            var type = ResolveType(item.Type, $"version {item.Version} of artifact '{item.ArtifactId}'");
            var data = DeserializeData(item.Data, type, item.ContentHash,
                $"version {item.Version} of artifact '{item.ArtifactId}'");
            if (!versions.TryGetValue(item.ArtifactId, out var list))
            {
                list = [];
                versions[item.ArtifactId] = list;
            }
            list.Add(new ArtifactVersion(item.ArtifactId, item.Version, type, data, item.ContentHash,
                item.CommitId, item.CreatedAt));
        }
        foreach (var artifact in artifacts)
        {
            EnsureVersion(versions, artifact);
        }
        foreach (var artifact in deleted.Values)
        {
            EnsureVersion(versions, artifact);
        }

        var events = snapshot.Events.Select(evt => new ArtifactEvent(
            evt.Type,
            ResolveType(evt.ArtifactType, $"event for artifact '{evt.ArtifactId}'"),
            evt.ArtifactId)).ToArray();
        return Context.Restore(
            timeProvider ?? TimeProvider.System,
            snapshot.Version,
            artifacts,
            versions,
            deleted,
            snapshot.Relations,
            events,
            snapshot.Commits,
            baseVersion: snapshot.BaseVersion);
    }

    /// <summary>Serializes the context to compact JSON.</summary>
    public static string ToJson(Context context) =>
        JsonSerializer.Serialize(ToSnapshot(context), JsonDefaults.Options);

    /// <summary>Restores a context from JSON produced by <see cref="ToJson"/>.</summary>
    /// <exception cref="ContextSerializationException">The JSON is invalid or the snapshot cannot be restored.</exception>
    public static Context FromJson(string json, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        try
        {
            var snapshot = JsonSerializer.Deserialize<ContextSnapshot>(json, JsonDefaults.Options)
                           ?? throw new ContextSerializationException("context JSON is null");
            return FromSnapshot(snapshot, timeProvider);
        }
        catch (JsonException ex)
        {
            throw new ContextSerializationException("invalid context JSON", ex);
        }
    }

    /// <summary>Writes the context JSON to a file atomically.</summary>
    public static void SaveFile(Context context, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, ToJson(context), new UTF8Encoding(false));
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Loads a context from a file written by <see cref="SaveFile"/>.</summary>
    public static Context LoadFile(string path, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"context file not found: {path}", path);
        }
        return FromJson(File.ReadAllText(path, Encoding.UTF8), timeProvider);
    }

    /// <summary>Writes the context JSON to a file atomically without blocking on file I/O.</summary>
    public static async ValueTask SaveFileAsync(
        Context context,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, ToJson(context), new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Loads a context from a file written by <see cref="SaveFileAsync"/> without blocking.</summary>
    public static async ValueTask<Context> LoadFileAsync(
        string path,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"context file not found: {path}", path);
        }
        var json = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return FromJson(json, timeProvider);
    }

    private static ArtifactSnapshot ToSnapshot(IArtifact artifact) => new()
    {
        Id = artifact.Id,
        Type = artifact.TypeId,
        Data = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, JsonDefaults.Options),
        Version = artifact.Version,
        ContentHash = artifact.ContentHash,
        CreatedAt = artifact.CreatedAt,
        ProducedBy = artifact.ProducedBy,
    };

    private static ArtifactVersionSnapshot ToSnapshot(ArtifactVersion version) => new()
    {
        ArtifactId = version.ArtifactId,
        Version = version.Version,
        Type = ArtifactTypes.IdOf(version.DataType),
        Data = JsonSerializer.SerializeToElement(version.Data, version.DataType, JsonDefaults.Options),
        ContentHash = version.ContentHash,
        CommitId = version.CommitId,
        CreatedAt = version.CreatedAt,
    };

    private static IArtifact RestoreArtifact(ArtifactSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Type);
        var type = ResolveType(snapshot.Type, $"artifact '{snapshot.Id}'");
        var data = DeserializeData(snapshot.Data, type, snapshot.ContentHash, $"artifact '{snapshot.Id}'");
        return ArtifactFactory.Create(type, snapshot.Id, data, snapshot.Version, snapshot.ContentHash,
            snapshot.CreatedAt, snapshot.ProducedBy);
    }

    private static Type ResolveType(string typeId, string where)
    {
        if (!ArtifactTypes.TryResolve(typeId, out var type) || type is null)
        {
            throw new ContextSerializationException(
                $"unknown artifact type '{typeId}' in {where}; register it with ArtifactTypes.Register<T>() before deserializing");
        }
        return type;
    }

    private static object DeserializeData(JsonElement element, Type type, string expectedHash, string where)
    {
        object? data;
        try
        {
            data = element.Deserialize(type, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            throw new ContextSerializationException($"{where}: cannot deserialize payload", ex);
        }
        if (data is null)
        {
            throw new ContextSerializationException($"{where}: payload is null");
        }
        var computed = Hashing.ContentHash(data);
        if (!string.Equals(computed, expectedHash, StringComparison.Ordinal))
        {
            throw new ContextSerializationException(
                $"{where}: content hash mismatch (expected {expectedHash}, computed {computed})");
        }
        return RestoreTypedPayload(data);
    }

    private static object RestoreTypedPayload(object data)
    {
        if (data is not PendingAction { Payload: JsonElement element, PayloadType: { Length: > 0 } typeId } action)
        {
            return data;
        }
        if (!ArtifactTypes.TryResolve(typeId, out var payloadType) || payloadType is null)
        {
            throw new ContextSerializationException(
                $"pending action '{action.IdempotencyKey}' has unknown payload type '{typeId}'; " +
                "register it with ArtifactTypes.Register<T>() before deserializing");
        }
        var payload = element.Deserialize(payloadType, JsonDefaults.Options)
                      ?? throw new ContextSerializationException(
                          $"pending action '{action.IdempotencyKey}' has a null payload");
        return action with { Payload = payload };
    }

    private static void EnsureVersion(Dictionary<string, List<ArtifactVersion>> versions, IArtifact artifact)
    {
        if (!versions.TryGetValue(artifact.Id, out var list))
        {
            list = [];
            versions[artifact.Id] = list;
        }
        if (!list.Any(version => version.Version == artifact.Version))
        {
            list.Add(new ArtifactVersion(artifact.Id, artifact.Version, artifact.DataType, artifact.Data,
                artifact.ContentHash, null, artifact.CreatedAt));
            list.Sort((left, right) => left.Version.CompareTo(right.Version));
        }
    }
}
