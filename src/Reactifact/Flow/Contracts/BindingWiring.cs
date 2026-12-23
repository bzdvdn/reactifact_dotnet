namespace Reactifact;

/// <summary>One input binding of a node in the static wiring contract.</summary>
/// <param name="Name">Binding name used by <c>NodeContext</c> lookups.</param>
/// <param name="Type">Stable type id of the artifact selected by the port.</param>
/// <param name="Event">Lifecycle event selected by the port.</param>
/// <param name="Trigger">True when matching events wake the node.</param>
/// <param name="Optional">True when an absent input does not gate the node.</param>
/// <param name="Many">True when all matching artifacts are delivered.</param>
/// <param name="Debounced">True when matching events collapse into one wake per generation.</param>
/// <param name="IncludeSubclasses">True when subclasses of the artifact type also match.</param>
public sealed record BindingWiring(
    string Name,
    string Type,
    PortEvent Event,
    bool Trigger,
    bool Optional,
    bool Many,
    bool Debounced,
    bool IncludeSubclasses)
{
    /// <summary>Stable type ids of the alternative ports for an AnyOf binding.</summary>
    public IReadOnlyList<string> AnyOfTypes { get; init; } = [];

    /// <summary>Join group id for correlated join bindings, or null.</summary>
    public int? JoinGroup { get; init; }

    /// <summary>True when the binding ignores the node-level correlation scope.</summary>
    public bool Unscoped { get; init; }
}
