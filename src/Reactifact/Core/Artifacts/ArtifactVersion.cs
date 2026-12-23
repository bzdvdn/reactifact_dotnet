namespace Reactifact;

/// <summary>One immutable artifact revision in the context history.</summary>
/// <param name="ArtifactId">Artifact id.</param>
/// <param name="Version">Artifact version.</param>
/// <param name="DataType">CLR type of the payload.</param>
/// <param name="Data">Payload at this version.</param>
/// <param name="ContentHash">Content hash of the payload.</param>
/// <param name="CommitId">Commit that created this revision, when known.</param>
/// <param name="CreatedAt">Creation time of this revision.</param>
public sealed record ArtifactVersion(
    string ArtifactId,
    int Version,
    Type DataType,
    object Data,
    string ContentHash,
    string? CommitId = null,
    DateTimeOffset? CreatedAt = null)
{
    /// <summary>Stable type id of the payload.</summary>
    public string TypeId => ArtifactTypes.IdOf(DataType);
}
