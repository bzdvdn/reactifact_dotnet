namespace Reactifact;

/// <summary>Result of replaying a seed context and comparing deterministic state hashes.</summary>
public sealed record ReplayReport
{
    /// <summary>True when the replay hash and outcome match the first run and the expected hash (when supplied).</summary>
    public bool Verified { get; init; }

    /// <summary>The expected hash supplied by the caller, or an empty string when not supplied.</summary>
    public string ExpectedHash { get; init; } = "";

    /// <summary>Hash reached by the first run on the original seed context.</summary>
    public string ActualHash { get; init; } = "";

    /// <summary>Hash reached by the second run on the restored seed context.</summary>
    public string ReplayedHash { get; init; } = "";

    /// <summary>Outcome of the first run.</summary>
    public RunOutcome FirstOutcome { get; init; }

    /// <summary>Outcome of the replayed run.</summary>
    public RunOutcome ReplayOutcome { get; init; }

    /// <summary>Number of node executions in the replayed run.</summary>
    public int Runs { get; init; }
}
