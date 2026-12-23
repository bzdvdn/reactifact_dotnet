namespace Reactifact.Knowledge;

/// <summary>A piece of canonical content ready for embedding.</summary>
public sealed record Chunk
{
    /// <summary>Chunk text.</summary>
    public string Text { get; init; } = "";
    /// <summary>Parent document URI.</summary>
    public string SourceUri { get; init; } = "";
    /// <summary>Chunk metadata (heading, section_index, chunk_index, documentId, acl, ...).</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();
}
