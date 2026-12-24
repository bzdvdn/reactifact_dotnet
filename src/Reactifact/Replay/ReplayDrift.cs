namespace Reactifact;

/// <summary>
/// State/candidate drift found before retrying an ambiguous join.
/// <see cref="Mode"/> distinguishes a true same-state replay from a fresh run
/// whose drift was explicitly accepted and from a rejected mismatch.
/// </summary>
public sealed record ReplayDrift
{
    /// <summary>Context hash recorded in the ambiguous join error.</summary>
    public string ExpectedSha256 { get; init; } = "";

    /// <summary>Current context hash.</summary>
    public string ActualSha256 { get; init; } = "";

    /// <summary>True when expected and actual context hashes match.</summary>
    public bool HashMatches { get; init; }

    /// <summary>Candidate artifact ids that disappeared since the error.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Recognized candidates whose version or content changed.</summary>
    public IReadOnlyList<JoinCandidateDiff> Changed { get; init; } = [];

    /// <summary>New same-type artifacts matching the join key.</summary>
    public IReadOnlyList<JoinCandidate> Added { get; init; } = [];

    /// <summary>Replay verdict.</summary>
    public ReplayMode Mode { get; init; } = ReplayMode.Drift;

    /// <summary>True when drift was explicitly accepted.</summary>
    public bool Accepted { get; init; }

    /// <summary>Reason recorded for an accepted drift.</summary>
    public string Reason { get; init; } = "";

    /// <summary>Actor that accepted the drift.</summary>
    public string Actor { get; init; } = "";

    /// <summary>True when any recorded candidate is missing, changed or added.</summary>
    public bool CandidatesChanged => Missing.Count > 0 || Changed.Count > 0 || Added.Count > 0;

    /// <summary>Returns the drift as a JSON-safe dictionary.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["expectedSha256"] = ExpectedSha256,
        ["actualSha256"] = ActualSha256,
        ["hashMatches"] = HashMatches,
        ["missing"] = Missing,
        ["changed"] = Changed.Select(item => new Dictionary<string, object?>
        {
            ["artifactId"] = item.ArtifactId,
            ["recordedVersion"] = item.RecordedVersion,
            ["recordedHash"] = item.RecordedHash,
            ["currentVersion"] = item.CurrentVersion,
            ["currentHash"] = item.CurrentHash,
        }).ToArray(),
        ["added"] = Added.Select(item => new Dictionary<string, object?>
        {
            ["artifactId"] = item.ArtifactId,
            ["artifactType"] = item.ArtifactType,
            ["version"] = item.Version,
            ["contentHash"] = item.ContentHash,
        }).ToArray(),
        ["mode"] = Mode.Value,
        ["accepted"] = Accepted,
        ["reason"] = Reason,
        ["actor"] = Actor,
        ["candidatesChanged"] = CandidatesChanged,
    };
}
