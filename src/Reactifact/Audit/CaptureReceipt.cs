namespace Reactifact;

/// <summary>One <see cref="SourceCapture"/> found in an answer's provenance chain.</summary>
public sealed record CaptureReceipt
{
    /// <summary>Capture artifact id.</summary>
    public string ArtifactId { get; init; } = "";

    /// <summary>Canonical content hash of the capture artifact.</summary>
    public string ArtifactSha256 { get; init; } = "";

    /// <summary>Configured source id.</summary>
    public string SourceId { get; init; } = "";

    /// <summary>Source locator.</summary>
    public string Locator { get; init; } = "";

    /// <summary>Optional fragment inside the locator.</summary>
    public string Fragment { get; init; } = "";

    /// <summary>Capture status.</summary>
    public CaptureStatus Status { get; init; } = CaptureStatus.Ok;

    /// <summary>SHA-256 of the original source bytes.</summary>
    public string RawSha256 { get; init; } = "";

    /// <summary>Original source byte length.</summary>
    public int RawBytes { get; init; }

    /// <summary>Source MIME content type.</summary>
    public string ContentType { get; init; } = "";

    /// <summary>Source-side revision.</summary>
    public string SourceRevision { get; init; } = "";

    /// <summary>Extractor identity/config.</summary>
    public ExtractorIdentity? Extractor { get; init; }

    /// <summary>Retrieval parameters used to resolve the source.</summary>
    public IReadOnlyDictionary<string, object?> Retrieval { get; init; } =
        new Dictionary<string, object?>();

    /// <summary>True when raw bytes are archived in a capture store.</summary>
    public bool RawArchived { get; init; }

    /// <summary>Failure reason when capture failed.</summary>
    public string Error { get; init; } = "";

    /// <summary>Attestations attached to the capture.</summary>
    public IReadOnlyList<Attestation> Attestations { get; init; } = [];

    /// <summary>Sorted key ids/attestor ids shared by multiple attestations.</summary>
    public IReadOnlyList<string> AttestationKeyCollisions { get; init; } = [];

    /// <summary>
    /// Sorted output digests produced by multiple distinct principals for
    /// non-deterministic extractors; empty for deterministic extractors.
    /// </summary>
    public IReadOnlyList<string> AttestationOutputCollisions { get; init; } = [];
}
