namespace Reactifact;

/// <summary>Serializable snapshot of a pending runtime event.</summary>
public sealed record EventSnapshot
{
    /// <summary>Kind of state change.</summary>
    public EventType Type { get; init; }

    /// <summary>Stable type id of the affected payload.</summary>
    public string ArtifactType { get; init; } = "";

    /// <summary>Id of the affected artifact.</summary>
    public string ArtifactId { get; init; } = "";
}
