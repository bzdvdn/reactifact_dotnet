namespace Reactifact;

/// <summary>In-memory trace of one runtime turn: generations, node spans and the final hash.</summary>
public sealed record RunTrace
{
    /// <summary>Unique trace id.</summary>
    public string Id { get; init; } = "";

    /// <summary>Flow name.</summary>
    public string Flow { get; init; } = "";

    /// <summary>Why the run stopped.</summary>
    public RunOutcome Outcome { get; init; }

    /// <summary>Wall-clock start time of the turn.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Wall-clock duration of the turn in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>Number of node executions in the turn.</summary>
    public int Runs { get; init; }

    /// <summary>Number of generations in the turn.</summary>
    public int Iterations { get; init; }

    /// <summary>Number of isolated node failures.</summary>
    public int Errors { get; init; }

    /// <summary>Final context hash, matching <see cref="RunResult.Hash"/>.</summary>
    public string Hash { get; init; } = "";

    /// <summary>Generation summaries in execution order.</summary>
    public IReadOnlyList<GenerationTrace> Generations { get; init; } = [];

    /// <summary>Node spans ordered by generation and work index.</summary>
    public IReadOnlyList<NodeSpan> Spans { get; init; } = [];

    /// <summary>Tool invocations made during the run, ordered by sequence.</summary>
    public IReadOnlyList<ToolCallSpan> ToolCalls { get; init; } = [];

    /// <summary>LLM chat calls made during the run, ordered by sequence.</summary>
    public IReadOnlyList<LlmCallSpan> LlmCalls { get; init; } = [];

    /// <summary>Structured policy and validation decisions recorded during the run.</summary>
    public IReadOnlyList<TraceDecision> Decisions { get; init; } = [];

    /// <summary>Chat session id associated with this run, when known.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Owner/principal id associated with this run, when known.</summary>
    public string OwnerId { get; init; } = "";

    /// <summary>Workspace/tenant scope associated with this run, when known.</summary>
    public string Scope { get; init; } = "";

    /// <summary>Branch name for forked runs, when known.</summary>
    public string Branch { get; init; } = "";

    /// <summary>Parent run id for subflows/branches, when known.</summary>
    public string ParentRunId { get; init; } = "";

    /// <summary>Pending question resumed by this run, when any.</summary>
    public string ResumedQuestionId { get; init; } = "";

    /// <summary>All pending questions resumed by this run.</summary>
    public IReadOnlyList<string> ResumedQuestionIds { get; init; } = [];

    /// <summary>Pending questions created during this run.</summary>
    public IReadOnlyList<string> AskedQuestionIds { get; init; } = [];

    /// <summary>Optional application metadata attached to the trace.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>True when write-time trace limits truncated recorded data.</summary>
    public bool TraceTruncated { get; init; }
}
