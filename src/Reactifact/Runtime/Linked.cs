namespace Reactifact;

/// <summary>
/// Ergonomic node result: create/refresh an artifact with an optional explicit
/// id and provenance links. [Node] methods may return <c>Linked&lt;T&gt;</c>
/// (or a Task/ValueTask of it) instead of constructing <see cref="NodeOutput{T}"/>.
/// </summary>
/// <typeparam name="T">Artifact payload type.</typeparam>
public sealed record Linked<T>
{
    /// <summary>Creates a linked result.</summary>
    /// <param name="data">Artifact payload.</param>
    /// <param name="id">Optional explicit artifact id.</param>
    /// <param name="links">Provenance links attached to the created artifact.</param>
    public Linked(T data, string? id = null, params ProvenanceLink[] links)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (id is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }
        Data = data;
        Id = id;
        Links = links ?? [];
    }

    /// <summary>Artifact payload.</summary>
    public T Data { get; init; }

    /// <summary>Optional explicit artifact id.</summary>
    public string? Id { get; init; }

    /// <summary>Provenance links attached to the created artifact.</summary>
    public IReadOnlyList<ProvenanceLink> Links { get; init; }
}
