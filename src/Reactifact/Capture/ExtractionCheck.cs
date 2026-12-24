namespace Reactifact;

/// <summary>Result of re-running a deterministic extractor against pinned bytes.</summary>
public sealed record ExtractionCheck
{
    /// <summary>Status value when re-extraction matched the pinned artifact hash.</summary>
    public const string Match = "match";

    /// <summary>Status value when raw bytes or re-extracted content drifted.</summary>
    public const string Drift = "drift";

    /// <summary>Status value when extraction cannot be deterministically re-derived.</summary>
    public const string Unverifiable = "unverifiable";

    /// <summary>One of <see cref="Match"/>, <see cref="Drift"/> or <see cref="Unverifiable"/>.</summary>
    public string Status { get; init; } = "";

    /// <summary>Human-readable explanation for non-match outcomes.</summary>
    public string Reason { get; init; } = "";

    /// <summary>Expected hash (pinned raw digest or artifact content hash).</summary>
    public string ExpectedSha256 { get; init; } = "";

    /// <summary>Actual re-extracted hash when available.</summary>
    public string ActualSha256 { get; init; } = "";
}
