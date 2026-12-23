namespace Reactifact;

/// <summary>
/// An immutable handle to one version of a typed artifact payload. Equality is
/// by artifact identity (id, version and content hash), not by payload fields.
/// </summary>
/// <typeparam name="T">Artifact payload type.</typeparam>
public sealed class Artifact<T> : IArtifact, IEquatable<Artifact<T>>
{
    internal Artifact(
        string id,
        T data,
        int version,
        string contentHash,
        DateTimeOffset createdAt,
        string? producedBy)
    {
        Id = id;
        Data = data;
        Version = version;
        ContentHash = contentHash;
        CreatedAt = createdAt;
        ProducedBy = producedBy;
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <summary>The immutable typed payload of this version.</summary>
    public T Data { get; }

    /// <inheritdoc />
    public int Version { get; }

    /// <inheritdoc />
    public string ContentHash { get; }

    /// <inheritdoc />
    public DateTimeOffset CreatedAt { get; }

    /// <inheritdoc />
    public string? ProducedBy { get; }

    /// <inheritdoc />
    public Type DataType => typeof(T);

    /// <inheritdoc />
    public string TypeId => ArtifactTypes.IdOf(typeof(T));

    object IArtifact.Data => Data!;

    /// <inheritdoc />
    public bool Equals(Artifact<T>? other) =>
        other is not null &&
        Id == other.Id &&
        Version == other.Version &&
        ContentHash == other.ContentHash;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Artifact<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Version, ContentHash);

    /// <inheritdoc />
    public override string ToString() => $"Artifact<{typeof(T).Name}>({Id} v{Version})";
}
