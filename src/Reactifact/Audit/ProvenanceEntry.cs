namespace Reactifact;

/// <summary>One artifact in an answer's provenance chain, with its content hash.</summary>
/// <param name="ArtifactId">Artifact id.</param>
/// <param name="DataType">Payload type name.</param>
/// <param name="Version">Artifact version at the time of the report.</param>
/// <param name="Sha256">Canonical content hash of the payload.</param>
/// <param name="ProducedBy">Author of the commit that last wrote the artifact, or empty for seed state.</param>
/// <param name="CreatedAt">Creation time of the artifact revision.</param>
public sealed record ProvenanceEntry(
    string ArtifactId,
    string DataType,
    int Version,
    string Sha256,
    string ProducedBy = "",
    DateTimeOffset? CreatedAt = null);
