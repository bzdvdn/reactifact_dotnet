namespace Reactifact;

/// <summary>
/// Configurable traces-table column extracting a field from a run's artifact
/// payloads or from the session timeline.
/// </summary>
public sealed class TraceColumn
{
    /// <summary>Column label shown in the dashboard and used as the fields key.</summary>
    public required string Label { get; init; }

    /// <summary>Dotted field path into the artifact JSON data (empty for the whole object).</summary>
    public string Field { get; init; } = "";

    /// <summary>Optional single agent/node filter.</summary>
    public string? Agent { get; init; }

    /// <summary>Optional included agent/node names.</summary>
    public IReadOnlyList<string> Agents { get; init; } = [];

    /// <summary>Optional excluded agent/node names.</summary>
    public IReadOnlyList<string> ExcludeAgents { get; init; } = [];

    /// <summary>Optional artifact type id (full or short CLR type name) filter.</summary>
    public string? Type { get; init; }

    /// <summary>Which artifact side to inspect.</summary>
    public TraceColumnDirection Direction { get; init; } = TraceColumnDirection.Any;

    /// <summary>Index among matching refs; -1 (default) selects the most recent match.</summary>
    public int Index { get; init; } = -1;

    /// <summary>Run, session or related HITL run search scope.</summary>
    public TraceColumnScope Scope { get; init; } = TraceColumnScope.Run;

    /// <summary>Fallback display value when no match/data exists (default <c>—</c>).</summary>
    public string Default { get; init; } = "—";

    /// <summary>Only consider the artifact that triggered the span.</summary>
    public bool EventArtifact { get; init; }

    /// <summary>Optional allowed artifact op types, for example <c>create</c>/<c>update</c>.</summary>
    public IReadOnlyList<string>? OpTypes { get; init; }

    /// <summary>Optional HITL relation direction for <see cref="TraceColumnScope.RelatedRun"/>.</summary>
    public TraceColumnFollow Follow { get; init; }

    /// <summary>Artifact or timeline value source.</summary>
    public TraceColumnSource Source { get; init; } = TraceColumnSource.Artifact;
}
