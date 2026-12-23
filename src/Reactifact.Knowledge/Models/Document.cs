namespace Reactifact.Knowledge;

/// <summary>Canonical Content Tree v1: the extracted form before chunking.</summary>
public sealed record Document
{
    /// <summary>Canonical Content Tree schema version.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Stable document URI.</summary>
    public string Uri { get; init; } = "";
    /// <summary>Document title.</summary>
    public string Title { get; init; } = "";
    /// <summary>Heading-anchored sections.</summary>
    public IReadOnlyList<Section> Sections { get; init; } = [];
    /// <summary>Arbitrary JSON-safe metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();
}
