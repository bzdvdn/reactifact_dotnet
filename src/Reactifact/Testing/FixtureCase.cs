namespace Reactifact;

/// <summary>One pre-registered fixture: id, input digest and expected label.</summary>
public sealed record FixtureCase
{
    /// <summary>Stable fixture id.</summary>
    public string Id { get; init; } = "";

    /// <summary>SHA-256 digest of the fixture input bytes.</summary>
    public string InputSha256 { get; init; } = "";

    /// <summary>Expected extractor label.</summary>
    public string Expected { get; init; } = "";

    /// <summary>Arbitrary JSON-safe fixture metadata.</summary>
    public Dictionary<string, object?> Metadata { get; init; } = new();
}
