namespace Reactifact;

/// <summary>
/// Ergonomic node result: update an existing artifact by id with optional
/// optimistic concurrency. [Node] methods may return <c>Updated&lt;T&gt;</c>
/// (or a Task/ValueTask of it) instead of NodeOutput&lt;T&gt;.Updated.
/// </summary>
/// <typeparam name="T">Artifact payload type.</typeparam>
public sealed record Updated<T>
{
    /// <summary>Creates an update result.</summary>
    /// <param name="id">Id of the artifact to update.</param>
    /// <param name="data">New payload.</param>
    /// <param name="expectedVersion">Optional optimistic-concurrency guard.</param>
    public Updated(string id, T data, int? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(data);
        Id = id;
        Data = data;
        ExpectedVersion = expectedVersion;
    }

    /// <summary>Id of the artifact to update.</summary>
    public string Id { get; init; }

    /// <summary>New payload.</summary>
    public T Data { get; init; }

    /// <summary>Optional optimistic-concurrency guard.</summary>
    public int? ExpectedVersion { get; init; }
}
