namespace Reactifact.AI;

/// <summary>Record of one tool call, including its full and model-facing outputs.</summary>
public sealed record ToolObservation
{
    /// <summary>The requested tool call.</summary>
    public required LLMToolCall Call { get; init; }

    /// <summary>Full (untruncated) tool output or error text.</summary>
    public string Output { get; init; } = "";

    /// <summary>Compact model-facing output after truncation/compaction.</summary>
    public string ModelOutput { get; init; } = "";

    /// <summary>Error message when the call failed or was blocked.</summary>
    public string Error { get; init; } = "";

    /// <summary>True when the call completed without an error.</summary>
    public bool Ok => string.IsNullOrEmpty(Error);

    /// <summary>Number of executions attempted for this call.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Tool name (target name when resolved through a catalog).</summary>
    public string Tool => Call.Name;
}
