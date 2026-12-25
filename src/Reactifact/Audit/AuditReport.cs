namespace Reactifact;

/// <summary>
/// A reproducible record of an answer and the evidence behind it.
/// <see cref="ContextSha256"/> covers canonical state (artifact ids, types,
/// versions, content hashes and relations); the code, model and prompt version
/// markers are recorded separately alongside it.
/// </summary>
public sealed record AuditReport
{
    /// <summary>Optional session identifier.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Context version at report time.</summary>
    public int ContextVersion { get; init; }

    /// <summary>SHA-256 fingerprint of the canonical context state.</summary>
    public string ContextSha256 { get; init; } = "";

    /// <summary>The answer artifact entry.</summary>
    public required ProvenanceEntry Answer { get; init; }

    /// <summary>Artifacts reached by walking provenance from the answer, excluding the answer itself.</summary>
    public IReadOnlyList<ProvenanceEntry> Provenance { get; init; } = [];

    /// <summary>Provenance edges followed while walking from the answer.</summary>
    public IReadOnlyList<AuditRelation> Relations { get; init; } = [];

    /// <summary>Source locators found on artifacts in the provenance chain.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>Deployment code version (<c>REACTIFACT_CODE_VERSION</c> or the package version).</summary>
    public string CodeVersion { get; init; } = "";

    /// <summary>Whether the deployed code tree was dirty; null when unknown.</summary>
    public bool? CodeVersionDirty { get; init; }

    /// <summary>Model/provider identifier recorded with the receipt.</summary>
    public string ModelId { get; init; } = "";

    /// <summary>Caller-supplied prompt version marker.</summary>
    public string PromptVersion { get; init; } = "";

    /// <summary>Caller-supplied metadata, for example a domain policy version.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Capture receipts found in the answer's provenance chain.</summary>
    public IReadOnlyList<CaptureReceipt> Captures { get; init; } = [];

    /// <summary>Replay provenance records present in the context.</summary>
    public IReadOnlyList<ReplayRecord> Replays { get; init; } = [];

    /// <summary>Expectation manifests seeded in the context.</summary>
    public IReadOnlyList<ExpectationManifest> ExpectationManifests { get; init; } = [];

    /// <summary>Expectation results recorded in the context.</summary>
    public IReadOnlyList<ExpectationResult> ExpectationResults { get; init; } = [];

    /// <summary>Hash algorithm used for state and content fingerprints.</summary>
    public string HashAlgorithm { get; init; } = Audit.HashAlgorithm;

    /// <summary>Canonicalization tag used for the hashes in this receipt.</summary>
    public string HashCanonicalization { get; init; } = CanonicalJson.DefaultVersion;

    /// <summary>Exact state fields covered by the context hash.</summary>
    public string HashScope { get; init; } = Audit.ContextHashScope;
}
