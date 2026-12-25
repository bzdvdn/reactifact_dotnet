namespace Reactifact;

/// <summary>A structured policy or validation decision recorded during a run.</summary>
public sealed record TraceDecision
{
    /// <summary>Decision kind, for example <c>expectation_failed</c>.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Agent or node that made the decision.</summary>
    public string Agent { get; init; } = "";

    /// <summary>Step or node label associated with the decision.</summary>
    public string Step { get; init; } = "";

    /// <summary>Human-readable decision reason.</summary>
    public string Reason { get; init; } = "";

    /// <summary>Optional structured detail values.</summary>
    public IReadOnlyDictionary<string, object?> Detail { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);
}
