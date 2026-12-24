namespace Reactifact;

/// <summary>Store-side filter and pagination request for run traces.</summary>
public sealed record TraceQuery
{
    /// <summary>Exact session id filter, when set.</summary>
    public string? SessionId { get; init; }

    /// <summary>Exact owner id filter, when set.</summary>
    public string? OwnerId { get; init; }

    /// <summary>Include unowned traces when <see cref="OwnerId"/> is set.</summary>
    public bool IncludeUnowned { get; init; }

    /// <summary>Exact outcome name (case-insensitive), when set.</summary>
    public string? Outcome { get; init; }

    /// <summary>Exact workspace/tenant scope, when set.</summary>
    public string? Scope { get; init; }

    /// <summary>Exact branch name, when set.</summary>
    public string? Branch { get; init; }

    /// <summary>Exact parent run id, when set.</summary>
    public string? ParentRunId { get; init; }

    /// <summary>When set, require at least one node error (true) or none (false).</summary>
    public bool? HasErrors { get; init; }

    /// <summary>Substring search across serialized trace text, when set.</summary>
    public string? Search { get; init; }

    /// <summary>Maximum rows to return (default 100).</summary>
    public int Limit { get; init; } = 100;

    /// <summary>Rows to skip before returning results.</summary>
    public int Offset { get; init; }

    /// <summary>Order by save order descending when true (default), ascending otherwise.</summary>
    public bool NewestFirst { get; init; } = true;
}

/// <summary>A page of traces plus the total number of rows matching the query.</summary>
/// <param name="Items">Matching trace page in requested order.</param>
/// <param name="Total">Total number of matching traces before pagination.</param>
public sealed record TracePage(IReadOnlyList<RunTrace> Items, int Total);

/// <summary>
/// Optional store-side filtered, paginated trace query contract. Durable
/// stores should implement this so dashboards do not load the entire trace
/// history into memory.
/// </summary>
public interface ITraceQueryStore : ITraceStore
{
    /// <summary>Returns traces matching <paramref name="query"/> and the total match count.</summary>
    TracePage Query(TraceQuery query);
}
