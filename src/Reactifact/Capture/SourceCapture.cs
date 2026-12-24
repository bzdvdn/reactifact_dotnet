namespace Reactifact;

/// <summary>
/// Pins one source-to-artifact extraction step: raw source digest, extractor
/// identity/config and retrieval parameters. Stored as an ordinary artifact;
/// no wall-clock timestamp is kept inside the payload so
/// <see cref="Audit.ContextHash"/> stays reproducible.
/// </summary>
public sealed record SourceCapture
{
    /// <summary>Capture schema version.</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Configured source id.</summary>
    public string SourceId { get; init; } = "";

    /// <summary>Source-specific locator (path, URL, id).</summary>
    public string Locator { get; init; } = "";

    /// <summary>Optional fragment inside the locator.</summary>
    public string Fragment { get; init; } = "";

    /// <summary>Capture completion status.</summary>
    public CaptureStatus Status { get; init; } = CaptureStatus.Ok;

    /// <summary>SHA-256 hex digest of the original source bytes.</summary>
    public string RawSha256 { get; init; } = "";

    /// <summary>Original source byte length.</summary>
    public int RawBytes { get; init; }

    /// <summary>MIME content type of the source.</summary>
    public string ContentType { get; init; } = "";

    /// <summary>Source-side revision (ETag, commit, version).</summary>
    public string SourceRevision { get; init; } = "";

    /// <summary>Identity/config of the extraction step.</summary>
    public ExtractorIdentity? Extractor { get; init; }

    /// <summary>Retrieval parameters used to resolve the source.</summary>
    public Dictionary<string, object?> Retrieval { get; init; } = new();

    /// <summary>True when raw source bytes are archived in a capture store.</summary>
    public bool RawArchived { get; init; }

    /// <summary>Failure reason when resolving or extracting failed.</summary>
    public string Error { get; init; } = "";

    /// <summary>Optional external attestations about this capture.</summary>
    public IReadOnlyList<Attestation> Attestations { get; init; } = [];
}
