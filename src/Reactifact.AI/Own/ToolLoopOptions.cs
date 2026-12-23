namespace Reactifact.AI;

/// <summary>Limits and defaults for a <see cref="ToolLoop"/> run.</summary>
public sealed class ToolLoopOptions
{
    /// <summary>Maximum number of model calls in the loop (default 8).</summary>
    public int MaxIterations { get; init; } = 8;

    /// <summary>Maximum number of tool executions in the loop (default 16).</summary>
    public int MaxToolCalls { get; init; } = 16;

    /// <summary>Optional model id sent with every request.</summary>
    public string? Model { get; init; }

    /// <summary>Optional system prompt sent with every request.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Optional sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Optional maximum output tokens.</summary>
    public int? MaxOutputTokens { get; init; }
}
