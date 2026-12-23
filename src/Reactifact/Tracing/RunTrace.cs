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
}
