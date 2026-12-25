using System.Reflection;

namespace Reactifact;

public sealed partial class Context
{
    // -------------------------------------------------------- provenance

    /// <summary>Adds a provenance edge idempotently.</summary>
    public Relation Link(string sourceId, string relation, string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relation);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        EnsureMutable();
        var edge = new Relation(sourceId, relation, targetId);
        if (_relationSet.Add(edge))
        {
            _relations.Add(edge);
            _relationsBySource = null;
        }
        return edge;
    }

    /// <summary>Removes provenance edges matching the source and optional filters.</summary>
    public int Unlink(string sourceId, string? relation = null, string? targetId = null)
    {
        EnsureMutable();
        var removed = _relations.RemoveAll(r =>
            r.SourceId == sourceId &&
            (relation is null || r.RelationName == relation) &&
            (targetId is null || r.TargetId == targetId));
        if (removed > 0)
        {
            _relationSet.RemoveWhere(r =>
                r.SourceId == sourceId &&
                (relation is null || r.RelationName == relation) &&
                (targetId is null || r.TargetId == targetId));
            _relationsBySource = null;
        }
        return removed;
    }

    /// <inheritdoc />
    public IReadOnlyList<Relation> Relations(string? sourceId = null, string? relation = null,
        string? targetId = null)
    {
        var candidates = sourceId is not null ? SourceRelations(sourceId) : _relations;
        return candidates
            .Where(r =>
                (sourceId is null || r.SourceId == sourceId) &&
                (relation is null || r.RelationName == relation) &&
                (targetId is null || r.TargetId == targetId))
            .ToArray();
    }

    private List<Relation> SourceRelations(string sourceId)
    {
        if (_relationsBySource is null)
        {
            var index = new Dictionary<string, List<Relation>>(StringComparer.Ordinal);
            foreach (var edge in _relations)
            {
                if (!index.TryGetValue(edge.SourceId, out var list))
                {
                    list = [];
                    index[edge.SourceId] = list;
                }
                list.Add(edge);
            }
            _relationsBySource = index;
        }
        return _relationsBySource.TryGetValue(sourceId, out var found) ? found : [];
    }

    private IReadOnlyList<string> StaleDependents(string artifactId) => _staleDependents.For(artifactId);

    /// <inheritdoc />
    public IReadOnlyList<Relation> Incoming(string targetId, string? relation = null) =>
        Relations(targetId: targetId, relation: relation);

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> Related(string sourceId, string? relation = null)
    {
        var result = new List<IArtifact>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edge in Relations(sourceId: sourceId, relation: relation))
        {
            if (_artifacts.TryGetValue(edge.TargetId, out var artifact) && seen.Add(edge.TargetId))
            {
                result.Add(artifact);
            }
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<IArtifact> IncomingArtifacts(string targetId, string? relation = null) =>
        Relations(targetId: targetId, relation: relation)
            .Select(r => _artifacts.TryGetValue(r.SourceId, out var a) ? a : null)
            .Where(a => a is not null)
            .Cast<IArtifact>()
            .DistinctBy(a => a.Id)
            .ToArray();

    /// <inheritdoc />
    public IReadOnlyList<ProvenanceStep> Why(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return Why(artifact.Id, relations, maxDepth);
    }

    /// <inheritdoc />
    public IReadOnlyList<ProvenanceStep> Why(string artifactId, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        var allowed = relations is null ? null : new HashSet<string>(relations, StringComparer.Ordinal);
        var result = new List<ProvenanceStep>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { artifactId };
        var queue = new Queue<(string Id, int Depth)>();
        queue.Enqueue((artifactId, 0));
        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (maxDepth is not null && depth >= maxDepth)
            {
                continue;
            }
            foreach (var edge in SourceRelations(current))
            {
                if (allowed is not null && !allowed.Contains(edge.RelationName))
                {
                    continue;
                }
                if (!_artifacts.TryGetValue(edge.TargetId, out var target))
                {
                    continue;
                }
                result.Add(new ProvenanceStep(edge.RelationName, target, depth + 1));
                if (seen.Add(edge.TargetId))
                {
                    queue.Enqueue((edge.TargetId, depth + 1));
                }
            }
        }
        return result;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Sources(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var found = new List<string>();
        var items = new List<IArtifact> { artifact };
        items.AddRange(Why(artifact, relations, maxDepth).Select(step => step.Artifact));
        foreach (var item in items)
        {
            var locator = LocatorOf(item.Data);
            if (!string.IsNullOrEmpty(locator) && !found.Contains(locator, StringComparer.Ordinal))
            {
                found.Add(locator);
            }
        }
        return found;
    }

    private static string? LocatorOf(object data)
    {
        var property = data.GetType().GetProperty("Locator", BindingFlags.Public | BindingFlags.Instance);
        return property?.PropertyType == typeof(string) ? property.GetValue(data) as string : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<Relation> DanglingRelations() =>
        _relations.Where(r => !_artifacts.ContainsKey(r.SourceId) || !_artifacts.ContainsKey(r.TargetId))
            .ToArray();

}
