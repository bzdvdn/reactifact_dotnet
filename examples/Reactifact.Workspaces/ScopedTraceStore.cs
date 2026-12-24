using Reactifact;

namespace Reactifact.WorkspacesExample;

/// <summary>Trace store view restricted to one workspace scope while saving to a shared store.</summary>
public sealed class ScopedTraceStore : ITraceStore
{
    private readonly ITraceStore _inner;
    private readonly string _scope;

    /// <summary>Creates a scoped view over a shared store.</summary>
    public ScopedTraceStore(ITraceStore inner, string scope)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        _scope = scope;
    }

    /// <summary>Workspace scope exposed by this view.</summary>
    public string Scope => _scope;

    /// <summary>Shared underlying store containing every workspace.</summary>
    public ITraceStore Inner => _inner;

    /// <inheritdoc />
    public void Save(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        _inner.Save(trace);
    }

    /// <inheritdoc />
    public RunTrace? Latest() => _inner.List().LastOrDefault(Matches);

    /// <inheritdoc />
    public RunTrace? Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var trace = _inner.Get(id);
        return trace is not null && Matches(trace) ? trace : null;
    }

    /// <inheritdoc />
    public IReadOnlyList<RunTrace> List() => _inner.List().Where(Matches).ToArray();

    /// <inheritdoc />
    public void Clear() => _inner.Clear();

    private bool Matches(RunTrace trace) => string.Equals(trace.Scope, _scope, StringComparison.Ordinal);
}
