namespace Reactifact;

/// <summary>Everything an online evaluator may read for one sampled run.</summary>
public sealed record OnlineEvalInput
{
    /// <summary>Trace/run id.</summary>
    public string TraceId { get; init; } = "";
    /// <summary>The sampled run trace.</summary>
    public RunTrace? Trace { get; init; }
    /// <summary>Rebuilt full context, when a context source is configured.</summary>
    public Context? Context { get; init; }
    /// <summary>Optional inputs for judge prompts.</summary>
    public IReadOnlyDictionary<string, object?> Inputs { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Extracted outputs (<c>answer</c>, <c>sources</c> or <c>artifacts</c>).</summary>
    public IReadOnlyDictionary<string, object?> Outputs { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);
    /// <summary>Optional ground truth attached before scoring.</summary>
    public IReadOnlyDictionary<string, object?> ReferenceOutputs { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);
}
