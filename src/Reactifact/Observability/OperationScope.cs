using System.Diagnostics;

namespace Reactifact;

/// <summary>
/// Active knowledge-operation scope. Disposing records the operation into the
/// active run trace (best-effort); outside a traced node it is a no-op.
/// </summary>
public sealed class OperationScope : IDisposable
{
    private readonly TraceCollector? _collector;
    private readonly string _node;
    private readonly int _generation;
    private readonly string _kind;
    private readonly string _name;
    private readonly string? _parentId;
    private readonly DateTimeOffset _startedAt;
    private readonly Stopwatch _watch;
    private readonly Dictionary<string, object?> _attributes;
    private readonly Action _restoreParent;
    private bool _finished;
    private bool _ok = true;
    private string? _error;

    internal OperationScope(
        TraceCollector collector,
        string node,
        int generation,
        string kind,
        string name,
        string id,
        string? parentId,
        int depth,
        DateTimeOffset startedAt,
        IReadOnlyDictionary<string, object?>? attributes,
        Action restoreParent)
    {
        _collector = collector;
        _node = node;
        _generation = generation;
        _kind = kind;
        _name = name;
        _parentId = parentId;
        _startedAt = startedAt;
        _watch = Stopwatch.StartNew();
        _attributes = attributes is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(attributes, StringComparer.Ordinal);
        _restoreParent = restoreParent;
        Id = id;
        Depth = depth;
    }

    /// <summary>Stable id of this operation within the span.</summary>
    public string Id { get; }

    /// <summary>Nesting level of this operation.</summary>
    public int Depth { get; }

    /// <summary>Mutable attributes dictionary; values are copied when the scope finishes.</summary>
    public IDictionary<string, object?> Attributes => _attributes;

    /// <summary>Marks the operation as failed (call before disposing or in <see cref="Finish"/>).</summary>
    public void Fail(string? error) => Finish(ok: false, error);

    /// <summary>Finishes and records the operation once.</summary>
    public void Finish(bool ok = true, string? error = null, IReadOnlyDictionary<string, object?>? attributes = null)
    {
        if (_finished)
        {
            return;
        }
        _finished = true;
        _ok = ok;
        _error = error;
        if (attributes is not null)
        {
            foreach (var pair in attributes)
            {
                _attributes[pair.Key] = pair.Value;
            }
        }
        try
        {
            _collector?.AddOperation(new TraceOperation
            {
                Agent = _node,
                Step = _node,
                Node = _node,
                Generation = _generation,
                Kind = _kind,
                Name = _name,
                Id = Id,
                ParentId = _parentId ?? "",
                Depth = Depth,
                LatencyMs = Math.Round(_watch.Elapsed.TotalMilliseconds, 1),
                Ok = _ok,
                Error = _error,
                Attributes = new Dictionary<string, object?>(_attributes, StringComparer.Ordinal),
                StartedAt = _startedAt,
            });
        }
        catch (Exception)
        {
            // Observability is best-effort and never breaks the run.
        }
        _restoreParent();
    }

    /// <inheritdoc />
    public void Dispose() => Finish(_ok, _error);
}
