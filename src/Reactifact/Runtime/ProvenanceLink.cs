namespace Reactifact;

/// <summary>An explicit provenance link attached to a node result.</summary>
/// <param name="Relation">Relation name, for example <see cref="Relations.SupportedBy"/>.</param>
/// <param name="TargetId">Id of the artifact the link points at.</param>
public sealed record ProvenanceLink(string Relation, string TargetId)
{
    /// <summary>Links the result to an existing artifact.</summary>
    public ProvenanceLink(string relation, IArtifact target)
        : this(relation, target is null ? throw new ArgumentNullException(nameof(target)) : target.Id)
    {
    }

    /// <summary>Links the result to an artifact planned in the same effects slot.</summary>
    public ProvenanceLink(string relation, EffectHandle target)
        : this(relation, target is null ? throw new ArgumentNullException(nameof(target)) : target.Id)
    {
    }
}
