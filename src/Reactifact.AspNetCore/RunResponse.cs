namespace Reactifact.AspNetCore;

/// <summary>Result of <c>POST /run</c>: outcome, state hash, active artifacts, relations and optional trace.</summary>
public sealed record RunResponse
{
    /// <summary>Flow name.</summary>
    public string Flow { get; init; } = "";

    /// <summary>Run outcome.</summary>
    public RunOutcome Outcome { get; init; }

    /// <summary>Reproducible fingerprint of the final context state.</summary>
    public string Hash { get; init; } = "";

    /// <summary>Number of node executions.</summary>
    public int Runs { get; init; }

    /// <summary>Number of generations.</summary>
    public int Iterations { get; init; }

    /// <summary>Number of isolated errors.</summary>
    public int Errors { get; init; }

    /// <summary>Wall-clock duration in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>Active artifacts in insertion order.</summary>
    public IReadOnlyList<ArtifactResponse> Artifacts { get; init; } = [];

    /// <summary>Provenance edges in insertion order.</summary>
    public IReadOnlyList<Relation> Relations { get; init; } = [];

    /// <summary>Run trace when tracing is enabled and <see cref="ReactifactApiOptions.IncludeTrace"/> is true.</summary>
    public RunTrace? Trace { get; init; }
}
