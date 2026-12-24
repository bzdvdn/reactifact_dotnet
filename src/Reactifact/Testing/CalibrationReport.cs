namespace Reactifact;

/// <summary>
/// Measured extraction quality on one frozen fixture manifest. Calibration is
/// evidence for this fixture distribution, not a per-run correctness certificate.
/// </summary>
public sealed record CalibrationReport
{
    /// <summary>Digest of the frozen manifest.</summary>
    public string ManifestSha256 { get; init; } = "";

    /// <summary>Extractor identity recorded in the report.</summary>
    public ExtractorIdentity Extractor { get; init; } = new();

    /// <summary>Total fixture/seed outcomes.</summary>
    public int N { get; init; }

    /// <summary>Seeds used for the runs.</summary>
    public IReadOnlyList<int> Seeds { get; init; } = [0];

    /// <summary>Number of passing outcomes.</summary>
    public int Passed { get; init; }

    /// <summary>Number of failed runs (fixture or extractor errors).</summary>
    public int Failed { get; init; }

    /// <summary>Calibration status.</summary>
    public CalibrationStatus Status { get; init; } = CalibrationStatus.Ok;

    /// <summary>False-negative rate over positive-label fixtures, or null when none exist.</summary>
    public double? FalseNegativeRate { get; init; }

    /// <summary>False-positive rate over negative-label fixtures, or null when none exist.</summary>
    public double? FalsePositiveRate { get; init; }

    /// <summary>Per-fixture/seed outcomes.</summary>
    public IReadOnlyList<CalibrationOutcome> Outcomes { get; init; } = [];

    /// <summary>Scope copied from the manifest.</summary>
    public string Scope { get; init; } = "";

    /// <summary>Caller-supplied report metadata.</summary>
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } =
        new Dictionary<string, object?>();
}
