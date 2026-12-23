namespace Reactifact;

/// <summary>
/// An ordered set of operations applied to a <see cref="Context"/> as one unit.
/// A patch either commits completely or not at all; a patch whose operations
/// are all no-ops does not create a commit.
/// </summary>
public sealed class Patch
{
    /// <summary>Author recorded in the commit.</summary>
    public string Author { get; set; } = "system";

    /// <summary>Operations in application order.</summary>
    public List<PatchOperation> Operations { get; } = [];

    /// <summary>Artifact ids read to produce this patch.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>True when the patch contains no operations.</summary>
    public bool IsEmpty => Operations.Count == 0;

    /// <summary>Appends a create (or refresh) operation.</summary>
    public Patch Create<T>(T data, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Operations.Add(new CreateOperation(id ?? AutoIds.For(data), data));
        return this;
    }

    /// <summary>Appends an update operation with an optional expected version.</summary>
    public Patch Update<T>(string id, T data, int? expectedVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(data);
        Operations.Add(new UpdateOperation(id, data, expectedVersion));
        return this;
    }

    /// <summary>Appends a delete operation.</summary>
    public Patch Delete(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Operations.Add(new DeleteOperation(id));
        return this;
    }

    /// <summary>Appends a provenance link operation.</summary>
    public Patch Link(string sourceId, string relation, string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        Operations.Add(new LinkOperation(sourceId, relation, targetId));
        return this;
    }

    /// <summary>Appends an unlink operation with optional relation and target filters.</summary>
    public Patch Unlink(string sourceId, string? relation = null, string? targetId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        Operations.Add(new UnlinkOperation(sourceId, relation, targetId));
        return this;
    }
}
