namespace Reactifact;

/// <summary>
/// Result of a captured source resolution: content plus evidence needed for an
/// auditable receipt. A source that cannot expose original bytes returns a
/// canonical representation with <see cref="Complete"/> = false (partial capture).
/// </summary>
public sealed record ResolvedSource
{
    /// <summary>Resolved content (text, <see cref="SourceTable"/>, domain object).</summary>
    public object? Content { get; init; }

    /// <summary>Original source bytes when available, otherwise canonical content bytes.</summary>
    public byte[]? Raw { get; init; }

    /// <summary>MIME content type of the source.</summary>
    public string ContentType { get; init; } = "";

    /// <summary>Source-side revision (ETag, commit, version).</summary>
    public string SourceRevision { get; init; } = "";

    /// <summary>True when raw source bytes or a source revision were pinned.</summary>
    public bool Complete { get; init; } = true;

    /// <summary>Additional retrieval notes merged into the capture.</summary>
    public Dictionary<string, object?> Notes { get; init; } = new();
}
