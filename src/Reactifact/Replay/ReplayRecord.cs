namespace Reactifact;

/// <summary>Provenance artifact recording a replay check before a retry run.</summary>
public sealed record ReplayRecord
{
    /// <summary>Replay check or accepted drift details.</summary>
    public ReplayDrift Drift { get; init; } = new();
}
