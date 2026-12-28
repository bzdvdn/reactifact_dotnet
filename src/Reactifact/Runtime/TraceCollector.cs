namespace Reactifact;

/// <summary>Collects generation and span records during one turn.</summary>
internal sealed class TraceCollector(
    string flowName,
    DateTimeOffset startedAt,
    string? runId = null,
    int maxOperationsPerSpan = 50)
{
    private readonly string _runId = runId ?? "run:" + Guid.NewGuid().ToString("N")[..16];
    private readonly List<GenerationTrace> _generations = [];
    private readonly List<NodeSpan> _spans = [];
    private readonly List<ToolCallSpan> _toolCalls = [];
    private readonly List<LlmCallSpan> _llmCalls = [];
    private readonly List<TraceOperation> _operations = [];
    private readonly List<TraceDecision> _decisions = [];
    private int _toolSequence;
    private int _llmSequence;
    private int _operationSequence;
    private int _operationAddSequence;
    private bool _truncated;
    private readonly int _maxOperationsPerSpan = maxOperationsPerSpan;

    public void AddGeneration(GenerationTrace generation) => _generations.Add(generation);

    public void AddSpans(IEnumerable<NodeSpan> spans) => _spans.AddRange(spans);

    public void AddToolCall(ToolCallSpan span) =>
        _toolCalls.Add(span with { Sequence = Interlocked.Increment(ref _toolSequence) });

    public void AddLlmCall(LlmCallSpan span) =>
        _llmCalls.Add(span with { Sequence = Interlocked.Increment(ref _llmSequence) });

    internal string NextOperationId() => $"op:{Interlocked.Increment(ref _operationSequence)}";

    public void AddOperation(TraceOperation operation)
    {
        lock (_operations)
        {
            _operations.Add(operation with { Sequence = Interlocked.Increment(ref _operationAddSequence) });
        }
    }

    internal IReadOnlyList<TraceOperation> TakeOperations(string node, int generation)
    {
        List<TraceOperation> matching;
        lock (_operations)
        {
            matching = _operations
                .Where(operation => string.Equals(operation.Node, node, StringComparison.Ordinal)
                                    && operation.Generation == generation)
                .OrderBy(operation => operation.Sequence)
                .ToList();
            if (matching.Count == 0)
            {
                return [];
            }
            var sequences = matching.Select(operation => operation.Sequence).ToHashSet();
            _operations.RemoveAll(operation => sequences.Contains(operation.Sequence));
        }
        if (_maxOperationsPerSpan > 0 && matching.Count > _maxOperationsPerSpan)
        {
            _truncated = true;
            matching = matching.Take(_maxOperationsPerSpan).ToList();
        }
        return matching;
    }

    public void AddDecision(TraceDecision decision) => _decisions.Add(decision);

    public RunTrace Build(RunStats stats, string hash)
    {
        var spans = _spans
            .OrderBy(span => span.Generation)
            .ThenBy(span => span.Index)
            .ToArray();
        var questionType = ArtifactTypes.IdOf(typeof(PendingQuestion));
        var asked = spans
            .SelectMany(span => span.WriteRefs)
            .Where(reference => reference.Type == questionType)
            .Select(reference => reference.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var resumed = spans
            .SelectMany(span => span.Reads)
            .Where(reference => reference.Type == questionType)
            .Select(reference => reference.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new RunTrace
        {
            Id = _runId,
            Flow = flowName,
            Outcome = stats.Outcome,
            StartedAt = startedAt,
            DurationMs = stats.Duration.TotalMilliseconds,
            Runs = stats.Runs,
            Iterations = stats.Iterations,
            Errors = stats.Errors,
            Hash = hash,
            Generations = _generations.ToArray(),
            Spans = spans,
            ToolCalls = _toolCalls.OrderBy(span => span.Sequence).ToArray(),
            LlmCalls = _llmCalls.OrderBy(span => span.Sequence).ToArray(),
            Decisions = _decisions.ToArray(),
            AskedQuestionIds = asked,
            ResumedQuestionIds = resumed,
            ResumedQuestionId = resumed.FirstOrDefault() ?? "",
            TraceTruncated = _truncated,
        };
    }
}
