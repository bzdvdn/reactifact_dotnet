namespace Reactifact;

/// <summary>
/// A node result describing an artifact to create (or refresh) with an
/// optional explicit id. Unlike <see cref="Linked{T}"/> it carries no explicit
/// provenance links: provenance is attached by the node's <c>provenance</c>
/// relation during the commit.
/// </summary>
/// <typeparam name="T">Artifact payload type.</typeparam>
public sealed record ArtifactDraft<T>
{
    /// <summary>Creates an artifact draft.</summary>
    /// <param name="data">Artifact payload.</param>
    /// <param name="id">Optional explicit artifact id; deterministic auto-id is used when omitted.</param>
    public ArtifactDraft(T data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (id is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }
        Data = data;
        Id = id;
    }

    /// <summary>Artifact payload.</summary>
    public T Data { get; init; }

    /// <summary>Optional explicit artifact id.</summary>
    public string? Id { get; init; }
}

/// <summary>Factory helpers for node authoring values such as <see cref="ArtifactDraft{T}"/>.</summary>
public static class Artifact
{
    /// <summary>Declares a new (or refreshed) artifact for the runtime to commit.</summary>
    /// <typeparam name="T">Artifact payload type.</typeparam>
    /// <param name="data">Artifact payload.</param>
    /// <param name="id">Optional explicit artifact id.</param>
    public static ArtifactDraft<T> Create<T>(T data, string? id = null) => new(data, id);
}
