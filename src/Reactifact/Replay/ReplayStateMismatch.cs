namespace Reactifact;

/// <summary>The Context is not the same state recorded in an <see cref="AmbiguousJoinError"/>.</summary>
public sealed class ReplayStateMismatch : Exception
{
    /// <summary>Creates a mismatch from the expected/actual context hashes and drift details.</summary>
    public ReplayStateMismatch(string expectedSha256, string actualSha256, ReplayDrift drift)
        : base(BuildMessage(expectedSha256, actualSha256, drift))
    {
        ArgumentNullException.ThrowIfNull(drift);
        ExpectedSha256 = expectedSha256;
        ActualSha256 = actualSha256;
        Drift = drift;
    }

    /// <summary>Context hash recorded in the ambiguous join error.</summary>
    public string ExpectedSha256 { get; }

    /// <summary>Current context hash.</summary>
    public string ActualSha256 { get; }

    /// <summary>Capture candidate/state drift details.</summary>
    public ReplayDrift Drift { get; }

    /// <summary>Returns the mismatch payload as a JSON-safe dictionary.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["error"] = nameof(ReplayStateMismatch),
        ["message"] = Message,
        ["expectedSha256"] = ExpectedSha256,
        ["actualSha256"] = ActualSha256,
        ["drift"] = Drift.ToDictionary(),
    };

    private static string BuildMessage(string expectedSha256, string actualSha256, ReplayDrift drift)
    {
        var details = new List<string>();
        if (drift.Missing.Count > 0)
        {
            details.Add($"missing=[{string.Join(", ", drift.Missing)}]");
        }
        if (drift.Changed.Count > 0)
        {
            details.Add("changed=" + string.Join(", ", drift.Changed.Select(item =>
                $"{item.ArtifactId}@{item.RecordedVersion}->{item.CurrentVersion}")));
        }
        if (drift.Added.Count > 0)
        {
            details.Add($"added=[{string.Join(", ", drift.Added.Select(item => item.ArtifactId))}]");
        }
        var suffix = details.Count > 0 ? $" ({string.Join("; ", details)})" : "";
        return $"replay state mismatch: expected context_sha256={(string.IsNullOrEmpty(expectedSha256) ? "(unrecorded)" : expectedSha256)}, " +
               $"actual={actualSha256}{suffix}";
    }
}
