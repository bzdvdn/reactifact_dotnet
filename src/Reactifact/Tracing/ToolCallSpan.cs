namespace Reactifact;

/// <summary>Trace record of one tool invocation made during a run.</summary>
public sealed record ToolCallSpan
{
    /// <summary>Monotonic call order inside the run, starting at 1.</summary>
    public int Sequence { get; init; }

    /// <summary>Tool name.</summary>
    public string Name { get; init; } = "";

    /// <summary>Optional tool group.</summary>
    public string? Group { get; init; }

    /// <summary>True when the tool declares destructive side effects.</summary>
    public bool Destructive { get; init; }

    /// <summary>True when the tool requires approval.</summary>
    public bool RequiresApproval { get; init; }

    /// <summary>True when the tool invocation completed without an error.</summary>
    public bool Succeeded { get; init; }

    /// <summary>Error message when the tool invocation failed.</summary>
    public string? Error { get; init; }

    /// <summary>Wall-clock duration of the tool invocation in milliseconds.</summary>
    public double DurationMs { get; init; }

    /// <summary>Node name that executed the tool, when known.</summary>
    public string? Node { get; init; }

    /// <summary>Generation number that executed the tool, when known.</summary>
    public int? Generation { get; init; }

    /// <summary>Wall-clock start time of the tool invocation, when recorded.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Raw JSON arguments passed to the tool, when recorded.</summary>
    public string? Arguments { get; init; }

    /// <summary>Serialized tool result, when recorded.</summary>
    public string? Output { get; init; }
}
