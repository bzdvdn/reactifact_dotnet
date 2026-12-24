namespace Reactifact;

/// <summary>One extractor run over one fixture/seed.</summary>
public sealed record CalibrationOutcome
{
    /// <summary>Fixture id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Seed passed to the extractor.</summary>
    public int Seed { get; init; }

    /// <summary>Expected label.</summary>
    public string Expected { get; init; } = "";

    /// <summary>Actual extractor label.</summary>
    public string Actual { get; init; } = "";

    /// <summary>True when the actual label matched the expected label.</summary>
    public bool Passed { get; init; }

    /// <summary>Error message for a missing/tampered fixture or extractor failure.</summary>
    public string Error { get; init; } = "";
}
