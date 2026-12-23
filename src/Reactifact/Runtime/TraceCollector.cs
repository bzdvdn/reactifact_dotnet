namespace Reactifact;

/// <summary>Collects generation and span records during one turn.</summary>
internal sealed class TraceCollector(string flowName, DateTimeOffset startedAt)
{
    private readonly List<GenerationTrace> _generations = [];
    private readonly List<NodeSpan> _spans = [];

    public void AddGeneration(GenerationTrace generation) => _generations.Add(generation);

    public void AddSpans(IEnumerable<NodeSpan> spans) => _spans.AddRange(spans);

    public RunTrace Build(RunStats stats, string hash)
    {
        var id = "run:" + Guid.NewGuid().ToString("N")[..16];
        return new RunTrace
        {
            Id = id,
            Flow = flowName,
            Outcome = stats.Outcome,
            StartedAt = startedAt,
            DurationMs = stats.Duration.TotalMilliseconds,
            Runs = stats.Runs,
            Iterations = stats.Iterations,
            Errors = stats.Errors,
            Hash = hash,
            Generations = _generations.ToArray(),
            Spans = _spans
                .OrderBy(span => span.Generation)
                .ThenBy(span => span.Index)
                .ToArray(),
        };
    }
}
