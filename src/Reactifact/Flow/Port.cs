namespace Reactifact;

/// <summary>
/// A typed edge in a flow: it selects an artifact type, a lifecycle event and
/// optional predicates. Use <see cref="Port{T}"/> methods to refine a port.
/// </summary>
public abstract class Port
{
    internal Port(PortState state) => State = state;

    internal PortState State { get; }

    /// <summary>The lifecycle event this port selects.</summary>
    public PortEvent Event => State.Event;

    /// <summary>True when matching this port wakes the node.</summary>
    public bool IsTrigger => State.IsTrigger;

    /// <summary>True when an absent input does not gate the node.</summary>
    public bool IsOptional => State.IsOptional;

    /// <summary>True when the binding reads all matching artifacts.</summary>
    public bool IsMany => State.IsMany;

    /// <summary>True when matching events collapse into one wake per generation.</summary>
    public bool IsDebounced => State.IsDebounced;

    /// <summary>The artifact type selected by this port.</summary>
    public Type ArtifactType => State.ArtifactType;

    internal bool MatchesEvent(ArtifactEvent evt, IReadOnlyContext context)
    {
        if (State.AnyOfPorts is not null)
        {
            return State.AnyOfPorts.Any(p => p.MatchesEvent(evt, context));
        }
        if (!MatchesType(evt.ArtifactType) || !CanWakeOn(evt.Type))
        {
            return false;
        }
        if (State.Predicate is null)
        {
            return true;
        }
        var artifact = evt.Type == EventType.ArtifactDeleted
            ? context.LastDeleted(evt.ArtifactId)
            : context.Get(evt.ArtifactId);
        return artifact is not null && MatchesPayload(artifact.Data);
    }

    internal bool MatchesArtifact(IArtifact artifact) =>
        MatchesType(artifact.DataType) && MatchesPayload(artifact.Data);

    internal bool MatchesPayload(object data)
    {
        if (State.Predicate is not null && !State.Predicate(data))
        {
            return false;
        }
        return State.AnyOfPorts is null ||
               State.AnyOfPorts.Any(p => p.MatchesType(data.GetType()) && p.MatchesPayload(data));
    }

    internal bool MatchesType(Type actual) =>
        actual == State.ArtifactType ||
        (State.IncludeSubclasses && State.ArtifactType.IsAssignableFrom(actual));

    internal bool CanWakeOn(EventType type) => State.Event switch
    {
        PortEvent.Created => type == EventType.ArtifactCreated,
        PortEvent.Updated => type == EventType.ArtifactUpdated,
        PortEvent.Changed => type is EventType.ArtifactCreated or EventType.ArtifactUpdated,
        PortEvent.Deleted => type == EventType.ArtifactDeleted,
        _ => false,
    };
}
