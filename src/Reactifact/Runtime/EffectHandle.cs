namespace Reactifact;

/// <summary>Non-generic handle to a planned artifact inside an <see cref="Effects"/> slot.</summary>
/// <param name="id">Planned artifact id.</param>
public abstract class EffectHandle(string id)
{
    /// <summary>The planned artifact id.</summary>
    public string Id { get; } = id;
}
