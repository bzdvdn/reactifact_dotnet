namespace Reactifact;

/// <summary>
/// Optional signed/verified claim by an external attestor. The framework
/// records the identity fields and delegates cryptographic verification to
/// the caller; independence and truth cannot be proven from inside the
/// provenance chain.
/// </summary>
public sealed record Attestation
{
    /// <summary>Principal that made the claim.</summary>
    public string AttestorId { get; init; } = "";

    /// <summary>Key identifier used by the attestor.</summary>
    public string KeyId { get; init; } = "";

    /// <summary>Optional nonce binding the attestation to one request.</summary>
    public string Nonce { get; init; } = "";

    /// <summary>Optional digest of the subject the attestation refers to.</summary>
    public string SubjectSha256 { get; init; } = "";

    /// <summary>Signature algorithm name.</summary>
    public string Algorithm { get; init; } = "";

    /// <summary>Signature bytes or identifier.</summary>
    public string Signature { get; init; } = "";

    /// <summary>Digest of the verdict/output bytes (for byte-identical collapse checks).</summary>
    public string OutputSha256 { get; init; } = "";
}
