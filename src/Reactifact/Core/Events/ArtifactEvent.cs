namespace Reactifact;

/// <summary>A derived record of a state change; events are never authored by hand.</summary>
/// <param name="Type">Kind of the change.</param>
/// <param name="ArtifactType">CLR type of the artifact payload.</param>
/// <param name="ArtifactId">Id of the affected artifact.</param>
public sealed record ArtifactEvent(EventType Type, Type ArtifactType, string ArtifactId)
{
    /// <summary>Stable type id of the artifact payload.</summary>
    public string TypeId => ArtifactTypes.IdOf(ArtifactType);

    /// <inheritdoc />
    public override string ToString() =>
        $"<Event {Type} {ArtifactType.Name} id={ArtifactId}>";
}
