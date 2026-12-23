namespace Reactifact;

/// <summary>
/// The scoped effect slot of one node execution: the low-level escape hatch
/// next to return-style <see cref="NodeOutput"/>. Operations commit atomically
/// together with the node result.
/// </summary>
public sealed class Effects
{
    private readonly IReadOnlyContext _readContext;
    private readonly Func<object, string> _newId;

    internal Effects(IReadOnlyContext readContext, Func<object, string> newId)
    {
        _readContext = readContext;
        _newId = newId;
    }

    internal List<PatchOperation> Operations { get; } = [];

    /// <summary>Plans a new artifact; an existing id becomes a refresh on commit.</summary>
    public EffectHandle<T> Create<T>(T data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (id is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }
        id ??= _newId(data);
        Operations.Add(new CreateOperation(id, data));
        return new EffectHandle<T>(this, id, data);
    }

    /// <summary>
    /// Idempotent create: returns null when the id already exists in the
    /// context or was already planned in this effects slot.
    /// </summary>
    public EffectHandle<T>? CreateOnce<T>(T data, string id)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_readContext.Get(id) is not null ||
            Operations.Any(op => op is CreateOperation create && create.Id == id))
        {
            return null;
        }
        return Create(data, id);
    }

    /// <summary>Creates or refreshes an artifact with an explicit id.</summary>
    public EffectHandle<T> Upsert<T>(T data, string id) => Create(data, id);

    internal EffectHandle<T> CreateSide<T>(T data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (id is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }
        id ??= _newId(data);
        Operations.Add(new CreateOperation(id, data) { Unconstrained = true });
        return new EffectHandle<T>(this, id, data);
    }

    internal EffectHandle<T>? CreateOnceSide<T>(T data, string id)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_readContext.Get(id) is not null ||
            Operations.Any(op => op is CreateOperation create && create.Id == id))
        {
            return null;
        }
        return CreateSide(data, id);
    }

    internal Effects UpdateSide<T>(string id, T data, int? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(data);
        Operations.Add(new UpdateOperation(id, data, expectedVersion) { Unconstrained = true });
        return this;
    }

    /// <summary>Plans an update of an existing artifact with an optional expected version.</summary>
    public Effects Update<T>(string id, T data, int? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(data);
        Operations.Add(new UpdateOperation(id, data, expectedVersion));
        return this;
    }

    /// <summary>Plans an update of an existing artifact handle.</summary>
    public Effects Update<T>(Artifact<T> artifact, T data, int? expectedVersion = null) =>
        Update(artifact?.Id ?? throw new ArgumentNullException(nameof(artifact)), data, expectedVersion);

    /// <summary>Plans a delete by artifact id.</summary>
    public Effects Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Operations.Add(new DeleteOperation(id));
        return this;
    }

    /// <summary>Plans a delete of an existing artifact.</summary>
    public Effects Delete(IArtifact artifact) =>
        Delete(artifact?.Id ?? throw new ArgumentNullException(nameof(artifact)));

    /// <summary>Plans a provenance link by artifact ids.</summary>
    public Effects Link(string sourceId, string relation, string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        Operations.Add(new LinkOperation(sourceId, relation, targetId));
        return this;
    }

    /// <summary>Plans a provenance link to an existing artifact.</summary>
    public Effects Link(string sourceId, string relation, IArtifact target) =>
        Link(sourceId, relation, target?.Id ?? throw new ArgumentNullException(nameof(target)));

    /// <summary>Plans removal of provenance edges matching the source and optional filters.</summary>
    public Effects Unlink(string sourceId, string? relation = null, string? targetId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        Operations.Add(new UnlinkOperation(sourceId, relation, targetId));
        return this;
    }
}
