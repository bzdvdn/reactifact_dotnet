namespace Reactifact;

/// <summary>
/// High-level, auto-injectable collaborator for nodes that need to produce
/// several artifacts or provenance edges alongside their return value. It is
/// the ergonomic counterpart of <see cref="Progress"/> for the low-level
/// <see cref="Effects"/> slot: use it instead of touching <c>ctx.Effects</c>.
/// </summary>
public sealed class Changes
{
    private readonly NodeContext _context;

    /// <summary>Creates a changes collaborator bound to a node context.</summary>
    /// <param name="context">Owning node context.</param>
    public Changes(NodeContext context) =>
        _context = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>Creates an artifact; an existing id becomes a refresh on commit.</summary>
    public EffectHandle<T> Create<T>(T data, string? id = null) where T : notnull =>
        _context.Effects.CreateSide(data, id);

    /// <summary>Creates an artifact once, returning null when the id already exists.</summary>
    public EffectHandle<T>? CreateOnce<T>(T data, string id) where T : notnull =>
        _context.Effects.CreateOnceSide(data, id);

    /// <summary>Updates an existing artifact by id.</summary>
    public Changes Update<T>(string id, T data, int? expectedVersion = null) where T : notnull
    {
        _context.Effects.UpdateSide(id, data, expectedVersion);
        return this;
    }

    /// <summary>Updates an existing artifact handle.</summary>
    public Changes Update<T>(Artifact<T> artifact, T data, int? expectedVersion = null) where T : notnull
    {
        _context.Effects.UpdateSide(artifact.Id, data, expectedVersion);
        return this;
    }

    /// <summary>Deletes an artifact by id.</summary>
    public Changes Delete(string id)
    {
        _context.Effects.Delete(id);
        return this;
    }

    /// <summary>Deletes an artifact handle.</summary>
    public Changes Delete(IArtifact artifact)
    {
        _context.Effects.Delete(artifact);
        return this;
    }

    /// <summary>Adds a provenance link by artifact ids.</summary>
    public Changes Link(string sourceId, string relation, string targetId)
    {
        _context.Effects.Link(sourceId, relation, targetId);
        return this;
    }

    /// <summary>Adds a provenance link to an artifact handle.</summary>
    public Changes Link(string sourceId, string relation, IArtifact target)
    {
        _context.Effects.Link(sourceId, relation, target);
        return this;
    }

    /// <summary>Removes matching provenance links.</summary>
    public Changes Unlink(string sourceId, string? relation = null, string? targetId = null)
    {
        _context.Effects.Unlink(sourceId, relation, targetId);
        return this;
    }
}
