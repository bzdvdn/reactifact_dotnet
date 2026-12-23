namespace Reactifact;

/// <summary>Typed handle returned by <see cref="Effects.Create{T}"/> for linking.</summary>
/// <typeparam name="T">Planned artifact payload type.</typeparam>
public sealed class EffectHandle<T> : EffectHandle
{
    private readonly Effects _effects;

    internal EffectHandle(Effects effects, string id, T data) : base(id)
    {
        _effects = effects;
        Data = data;
    }

    /// <summary>The planned payload.</summary>
    public T Data { get; }

    /// <summary>Links the planned artifact to an existing artifact.</summary>
    public EffectHandle<T> Link(string relation, IArtifact target) =>
        Link(relation, target.Id);

    /// <summary>Links the planned artifact to another planned artifact.</summary>
    public EffectHandle<T> Link(string relation, EffectHandle target) =>
        Link(relation, target.Id);

    /// <summary>Links the planned artifact to an artifact id.</summary>
    public EffectHandle<T> Link(string relation, string targetId)
    {
        _effects.Link(Id, relation, targetId);
        return this;
    }
}
