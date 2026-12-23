namespace Reactifact.Knowledge;

/// <summary>Common query parameters for index search and keyword search.</summary>
public sealed record IndexQuery
{
    /// <summary>Maximum hits to return (default 5).</summary>
    public int TopK { get; init; } = 5;
    /// <summary>Metadata equality filters.</summary>
    public IReadOnlyDictionary<string, string>? Filters { get; init; }
    /// <summary>Caller principals for ACL filtering; null means no filtering.</summary>
    public IReadOnlyList<string>? Principals { get; init; }
    /// <summary>Optional source id scope.</summary>
    public string? SourceId { get; init; }
}
