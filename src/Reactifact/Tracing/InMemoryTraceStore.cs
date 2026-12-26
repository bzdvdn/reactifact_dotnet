namespace Reactifact;

/// <summary>Thread-safe in-memory trace store with reviewer tags, useful for tests and local dashboards.</summary>
public sealed class InMemoryTraceStore :
    IAsyncTraceStore,
    ITraceQueryStore,
    IAsyncTraceQueryStore,
    ITraceReviewStore,
    IAsyncTraceReviewStore,
    IAsyncTraceDeletionStore
{
    private readonly object _gate = new();
    private readonly List<RunTrace> _traces = [];
    private readonly Dictionary<string, TraceTag> _tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, TraceTagAssignment>> _assignments = new(StringComparer.Ordinal);
    private readonly int? _maxTraces;

    /// <summary>Creates an in-memory store, optionally evicting the oldest traces above a limit.</summary>
    /// <param name="maxTraces">Maximum retained traces; null keeps all traces.</param>
    public InMemoryTraceStore(int? maxTraces = null)
    {
        if (maxTraces is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTraces), "maxTraces must be positive or null");
        }
        _maxTraces = maxTraces;
    }

    /// <summary>Configured retention limit, or null when unbounded.</summary>
    public int? MaxTraces => _maxTraces;

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        lock (_gate)
        {
            _traces.Add(trace);
            if (_maxTraces is { } max && _traces.Count > max)
            {
                var remove = _traces.Count - max;
                for (var i = 0; i < remove; i++)
                {
                    _assignments.Remove(_traces[i].Id);
                }
                _traces.RemoveRange(0, remove);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Save(trace);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Latest());
    }

    /// <inheritdoc />
    public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Get(id));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(List());
    }

    /// <inheritdoc />
    public ValueTask ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Clear();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<TracePage> QueryAsync(TraceQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Query(query));
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TraceTag>> ListTagsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(ListTags());
    }

    /// <inheritdoc />
    public ValueTask<int> TagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        string note = "",
        string color = "",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TagRuns(runIds, tag, note, color));
    }

    /// <inheritdoc />
    public ValueTask<int> UntagRunsAsync(
        IReadOnlyList<string> runIds,
        string tag,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(UntagRuns(runIds, tag));
    }

    /// <inheritdoc />
    public ValueTask SetTagColorAsync(
        string name,
        string color,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SetTagColor(name, color);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask RenameTagAsync(
        string oldName,
        string newName,
        string? color = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RenameTag(oldName, newName, color);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DeleteTagAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DeleteTag(name);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            var removed = _traces.RemoveAll(trace => string.Equals(trace.Id, id, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                _assignments.Remove(id);
            }
            return ValueTask.FromResult(removed);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<TraceTagAssignment>> AnnotationsAsync(
        string traceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Annotations(traceId));
    }

    /// <inheritdoc />
    public TracePage Query(TraceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Max(0, query.Limit);
        var offset = Math.Max(0, query.Offset);
        List<RunTrace> snapshot;
        lock (_gate)
        {
            snapshot = [.. _traces];
        }
        if (query.NewestFirst)
        {
            snapshot.Reverse();
        }
        var matches = snapshot.Where(trace => Matches(trace, query)).ToList();
        return new TracePage(matches.Skip(offset).Take(limit).ToArray(), matches.Count);
    }

    private static bool Matches(RunTrace trace, TraceQuery query)
    {
        if (!string.IsNullOrEmpty(query.SessionId) &&
            !string.Equals(trace.SessionId, query.SessionId, StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(query.OwnerId))
        {
            var ownerMatch = string.Equals(trace.OwnerId, query.OwnerId, StringComparison.Ordinal);
            var unownedMatch = query.IncludeUnowned && string.IsNullOrEmpty(trace.OwnerId);
            if (!ownerMatch && !unownedMatch)
            {
                return false;
            }
        }
        if (!string.IsNullOrEmpty(query.Outcome) &&
            !string.Equals(trace.Outcome.ToString(), query.Outcome, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(query.Scope) &&
            !string.Equals(trace.Scope, query.Scope, StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(query.Branch) &&
            !string.Equals(trace.Branch, query.Branch, StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(query.ParentRunId) &&
            !string.Equals(trace.ParentRunId, query.ParentRunId, StringComparison.Ordinal))
        {
            return false;
        }
        if (query.HasErrors is { } hasErrors &&
            (trace.Errors > 0 || trace.Spans.Any(span => !span.Succeeded)) != hasErrors)
        {
            return false;
        }
        if (!string.IsNullOrEmpty(query.Search))
        {
            var json = System.Text.Json.JsonSerializer.Serialize(trace, JsonDefaults.Options);
            if (!json.Contains(query.Search, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc />
    public RunTrace? Latest()
    {
        lock (_gate)
        {
            return _traces.Count == 0 ? null : _traces[^1];
        }
    }

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        lock (_gate)
        {
            return _traces.LastOrDefault(trace => trace.Id == id);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List()
    {
        lock (_gate)
        {
            return _traces.ToArray();
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        lock (_gate)
        {
            _traces.Clear();
            _tags.Clear();
            _assignments.Clear();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTag> ListTags()
    {
        lock (_gate)
        {
            return _tags.Values
                .Select(tag => tag with
                {
                    Count = _assignments.Values.Sum(map => map.ContainsKey(tag.Name) ? 1 : 0),
                })
                .OrderBy(tag => tag.Name, StringComparer.Ordinal)
                .ToArray();
        }
    }

    /// <inheritdoc />
    public int TagRuns(IReadOnlyList<string> runIds, string tag, string note = "", string color = "")
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        lock (_gate)
        {
            var existing = _traces.Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            var matched = runIds.Distinct(StringComparer.Ordinal).Where(existing.Contains).ToArray();
            if (matched.Length == 0)
            {
                return 0;
            }
            var now = DateTimeOffset.UtcNow;
            if (!_tags.TryGetValue(tag, out var current))
            {
                _tags[tag] = new TraceTag(tag, color ?? "", 0, now);
            }
            else if (!string.IsNullOrEmpty(color))
            {
                _tags[tag] = current with { Color = color };
            }
            var tagColor = _tags[tag].Color;
            foreach (var id in matched)
            {
                if (!_assignments.TryGetValue(id, out var map))
                {
                    map = new Dictionary<string, TraceTagAssignment>(StringComparer.Ordinal);
                    _assignments[id] = map;
                }
                map[tag] = new TraceTagAssignment(tag, note ?? "", tagColor, now, now);
            }
            return matched.Length;
        }
    }

    /// <inheritdoc />
    public int UntagRuns(IReadOnlyList<string> runIds, string tag)
    {
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        lock (_gate)
        {
            var removed = 0;
            foreach (var id in runIds.Distinct(StringComparer.Ordinal))
            {
                if (_assignments.TryGetValue(id, out var map) && map.Remove(tag))
                {
                    removed++;
                }
            }
            return removed;
        }
    }

    /// <inheritdoc />
    public void SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            _tags[name] = _tags.TryGetValue(name, out var existing)
                ? existing with { Color = color ?? "" }
                : new TraceTag(name, color ?? "", 0, DateTimeOffset.UtcNow);
        }
    }

    /// <inheritdoc />
    public void RenameTag(string oldName, string newName, string? color = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            if (color is not null)
            {
                SetTagColor(oldName, color);
            }
            return;
        }
        lock (_gate)
        {
            if (_tags.TryGetValue(oldName, out var existing))
            {
                _tags.Remove(oldName);
                _tags[newName] = existing with { Name = newName, Color = color ?? existing.Color };
            }
            else
            {
                _tags[newName] = new TraceTag(newName, color ?? "", 0, DateTimeOffset.UtcNow);
            }
            var newColor = _tags[newName].Color;
            foreach (var map in _assignments.Values)
            {
                if (map.Remove(oldName, out var assignment))
                {
                    map[newName] = assignment with { Tag = newName, Color = newColor, UpdatedAt = DateTimeOffset.UtcNow };
                }
            }
        }
    }

    /// <inheritdoc />
    public void DeleteTag(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            _tags.Remove(name);
            foreach (var map in _assignments.Values)
            {
                map.Remove(name);
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<TraceTagAssignment> Annotations(string traceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(traceId);
        lock (_gate)
        {
            return _assignments.TryGetValue(traceId, out var map)
                ? map.Values.OrderBy(item => item.Tag, StringComparer.Ordinal).ToArray()
                : [];
        }
    }
}
