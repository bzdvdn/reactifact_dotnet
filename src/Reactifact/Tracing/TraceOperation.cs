namespace Reactifact;

/// <summary>Canonical values for <see cref="TraceOperation.Kind"/> (Python <c>OperationKind</c>).</summary>
public static class OperationKinds
{
    /// <summary>Embedding provider / embedder call.</summary>
    public const string Embedding = "embedding";

    /// <summary>Vector/keyword index call.</summary>
    public const string Index = "index";

    /// <summary>Higher-level retrieval query.</summary>
    public const string Retrieval = "retrieval";

    /// <summary>Sandbox execution call.</summary>
    public const string Sandbox = "sandbox";
}

/// <summary>
/// A traced non-LLM knowledge operation made inside a node execution
/// (embedding, index or retrieval), mirroring Python <c>OperationRun</c>.
/// Text payloads and vectors are never stored; attributes keep counts and
/// scalar metadata only.
/// </summary>
public sealed record TraceOperation
{
    /// <summary>Monotonic operation order inside the run, starting at 1.</summary>
    public int Sequence { get; init; }

    /// <summary>Node/agent name that performed the operation.</summary>
    public string Agent { get; init; } = "";

    /// <summary>Enclosing step/produce name (the node name for typed steps).</summary>
    public string Step { get; init; } = "";

    /// <summary>Operation kind: embedding, index, retrieval, sandbox or custom.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Operation name, for example <c>knowledge.query</c> or <c>SqliteIndex.SearchAsync</c>.</summary>
    public string Name { get; init; } = "";

    /// <summary>Stable id within the span; children reference it via <see cref="ParentId"/>.</summary>
    public string Id { get; init; } = "";

    /// <summary>Enclosing operation id, empty for a root operation.</summary>
    public string ParentId { get; init; } = "";

    /// <summary>Nesting level: 0 for a root operation, 1 for nested calls.</summary>
    public int Depth { get; init; }

    /// <summary>Wall-clock duration of the operation in milliseconds.</summary>
    public double LatencyMs { get; init; }

    /// <summary>True when the operation completed without an error.</summary>
    public bool Ok { get; init; } = true;

    /// <summary>Error message when the operation failed.</summary>
    public string? Error { get; init; }

    /// <summary>Scalar attributes such as hits, texts, dimensions or source_id.</summary>
    public IReadOnlyDictionary<string, object?> Attributes { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Wall-clock start time of the operation.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    internal string Node { get; init; } = "";

    internal int Generation { get; init; }
}
