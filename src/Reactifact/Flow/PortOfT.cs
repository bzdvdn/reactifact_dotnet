namespace Reactifact;

/// <summary>Strongly typed port over artifact payload <typeparamref name="T"/>.</summary>
/// <typeparam name="T">Artifact payload type selected by the port.</typeparam>
public sealed class Port<T> : Port
{
    internal Port(PortState state) : base(state)
    {
    }

    internal new PortState State => base.State;

    /// <summary>Selects artifact creation events.</summary>
    public Port<T> Created() => With(State with { Event = PortEvent.Created });

    /// <summary>Selects artifact update events.</summary>
    public Port<T> Updated() => With(State with { Event = PortEvent.Updated });

    /// <summary>Selects creation and update events.</summary>
    public Port<T> Changed() => With(State with { Event = PortEvent.Changed });

    /// <summary>Selects deletion events.</summary>
    public Port<T> Deleted() => With(State with { Event = PortEvent.Deleted });

    /// <summary>Delivers the input without using this port as a wake trigger.</summary>
    public Port<T> Readonly() => With(State with { IsTrigger = false });

    /// <summary>Wakes only when the payload satisfies the predicate.</summary>
    public Port<T> Where(Func<T, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var previous = State.Predicate;
        Func<object, bool> combined = previous is null
            ? value => value is T typed && predicate(typed)
            : value => previous(value) && value is T typed && predicate(typed);
        return With(State with { Predicate = combined });
    }

    /// <summary>Collapses multiple matching events in one generation into one wake.</summary>
    public Port<T> Debounce() => With(State with { IsDebounced = true });

    /// <summary>Also wakes for subclasses of the port's artifact type.</summary>
    public Port<T> Subclasses() => With(State with { IncludeSubclasses = true });

    /// <summary>Allows the input to be absent without gating the node.</summary>
    public Port<T> Optional() => With(State with { IsOptional = true });

    /// <summary>Reads all matching artifacts instead of the latest one.</summary>
    public Port<T> Many() => With(State with { IsMany = true });

    /// <summary>
    /// Ignores the node-level correlation scope on this binding and reads
    /// matching artifacts across all scopes.
    /// </summary>
    public Port<T> Unscoped() => With(State with { IsUnscoped = true });

    /// <summary>Selects one branch of a discriminated artifact hierarchy.</summary>
    public Port<U> Case<U>() where U : T => new(State with
    {
        ArtifactType = typeof(U),
        ValueType = typeof(U),
    });

    private Port<T> With(PortState state) => new(state);
}
