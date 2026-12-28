using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Threading;

namespace Reactifact;

/// <summary>
/// OpenTelemetry-compatible <see cref="ActivitySource"/> instrumentation.
/// Activities are emitted for runs, generations and node executions; without
/// a registered listener the runtime pays only a null check.
/// </summary>
public static class ReactifactTelemetry
{
    /// <summary>The activity source name: <c>Reactifact</c>.</summary>
    public const string SourceName = "Reactifact";

    private static readonly AsyncLocal<TraceCollector?> ActiveCollector = new();

    private sealed record ActiveNodeInfo(string Node, int Generation);

    private sealed record ActiveOperationInfo(string Id, int Depth);

    private static readonly AsyncLocal<ActiveNodeInfo?> ActiveNode = new();

    private static readonly AsyncLocal<ActiveOperationInfo?> ActiveOperation = new();

    /// <summary>
    /// Records one tool invocation into the active run trace, when tool code
    /// executes inside a traced node. Does nothing outside a traced run.
    /// </summary>
    public static void RecordToolCall(
        string name,
        string? group,
        bool destructive,
        bool requiresApproval,
        bool succeeded,
        double durationMs,
        string? error = null,
        DateTimeOffset? startedAt = null,
        string? arguments = null,
        string? output = null)
    {
        RecordToolCompleted(name, succeeded, durationMs, destructive, requiresApproval);
        var collector = ActiveCollector.Value;
        var node = ActiveNode.Value;
        collector?.AddToolCall(new ToolCallSpan
        {
            Name = name,
            Group = group,
            Destructive = destructive,
            RequiresApproval = requiresApproval,
            Succeeded = succeeded,
            Error = error,
            DurationMs = durationMs,
            Node = node?.Node,
            Generation = node?.Generation,
            StartedAt = startedAt ?? DateTimeOffset.UtcNow,
            Arguments = arguments,
            Output = output,
        });
    }

    /// <summary>
    /// Records one LLM call into the active run trace, when chat code executes
    /// inside a traced node. Does nothing outside a traced run.
    /// </summary>
    public static void RecordLlmCall(
        string? model,
        long? promptTokens,
        long? completionTokens,
        bool succeeded,
        double durationMs,
        string? error = null,
        string? provider = null,
        string? response = null,
        IReadOnlyList<LlmMessageTrace>? messages = null,
        IReadOnlyList<string>? availableTools = null,
        IReadOnlyList<LlmToolCallTrace>? toolCalls = null,
        string? reasoning = null,
        DateTimeOffset? startedAt = null)
    {
        var node = ActiveNode.Value;
        ActiveCollector.Value?.AddLlmCall(new LlmCallSpan
        {
            Model = model,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            Succeeded = succeeded,
            Error = error,
            DurationMs = durationMs,
            Node = node?.Node,
            Generation = node?.Generation,
            StartedAt = startedAt ?? DateTimeOffset.UtcNow,
            Provider = provider,
            Response = response,
            Messages = messages ?? [],
            AvailableTools = availableTools ?? [],
            ToolCalls = toolCalls ?? [],
            Reasoning = reasoning,
        });
    }

    /// <summary>
    /// Starts a traced knowledge operation (embedding/index/retrieval) inside
    /// the active node span. Returns null outside a traced node; callers use
    /// <c>using var scope = ...</c> and optionally <see cref="OperationScope.Finish"/>.
    /// </summary>
    public static OperationScope? StartOperation(
        string kind,
        string name,
        IReadOnlyDictionary<string, object?>? attributes = null)
    {
        var collector = ActiveCollector.Value;
        var node = ActiveNode.Value;
        if (collector is null || node is null)
        {
            return null;
        }
        var parent = ActiveOperation.Value;
        var id = collector.NextOperationId();
        var depth = parent is null ? 0 : parent.Depth + 1;
        ActiveOperation.Value = new ActiveOperationInfo(id, depth);
        return new OperationScope(
            collector,
            node.Node,
            node.Generation,
            kind,
            name,
            id,
            parent?.Id,
            depth,
            DateTimeOffset.UtcNow,
            attributes,
            () => ActiveOperation.Value = parent);
    }

    /// <summary>
    /// Records one completed knowledge operation against the active node span
    /// (Python <c>RunTracer.record_operation</c>). Nested inside an active
    /// <see cref="StartOperation"/> scope it receives that scope as parent.
    /// </summary>
    public static void RecordOperation(
        string kind,
        string name,
        double latencyMs,
        bool ok = true,
        string? error = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
    {
        var collector = ActiveCollector.Value;
        var node = ActiveNode.Value;
        if (collector is null || node is null)
        {
            return;
        }
        var parent = ActiveOperation.Value;
        var id = collector.NextOperationId();
        var depth = parent is null ? 0 : parent.Depth + 1;
        collector.AddOperation(new TraceOperation
        {
            Agent = node.Node,
            Step = node.Node,
            Node = node.Node,
            Generation = node.Generation,
            Kind = kind,
            Name = name,
            Id = id,
            ParentId = parent?.Id ?? "",
            Depth = depth,
            LatencyMs = Math.Round(Math.Max(0.0, latencyMs), 1),
            Ok = ok,
            Error = error,
            Attributes = attributes is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : new Dictionary<string, object?>(attributes, StringComparer.Ordinal),
            StartedAt = DateTimeOffset.UtcNow.AddMilliseconds(-Math.Max(0.0, latencyMs)),
        });
    }

    internal static IDisposable BeginTraceScope(TraceCollector? collector, string? node = null, int? generation = null)
    {
        if (collector is null)
        {
            return NoopDisposable.Instance;
        }
        var previous = ActiveCollector.Value;
        var previousNode = ActiveNode.Value;
        ActiveCollector.Value = collector;
        ActiveNode.Value = node is null
            ? null
            : new ActiveNodeInfo(node, generation ?? 0);
        return new TraceScope(previous, previousNode);
    }

    private sealed class TraceScope(TraceCollector? previous, ActiveNodeInfo? previousNode) : IDisposable
    {
        public void Dispose()
        {
            ActiveCollector.Value = previous;
            ActiveNode.Value = previousNode;
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        public void Dispose()
        {
        }
    }

    /// <summary>The shared activity source for runtime and adapter instrumentation.</summary>
    public static readonly ActivitySource Source = new(
        SourceName,
        typeof(ReactifactTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0");

    /// <summary>Meter name used for OpenTelemetry-compatible runtime metrics.</summary>
    public const string MeterName = "Reactifact";

    /// <summary>Shared meter for runtime, node, LLM and tool metrics.</summary>
    public static readonly Meter Meter = new(
        MeterName,
        typeof(ReactifactTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0");

    private static readonly Counter<long> RunsCounter = Meter.CreateCounter<long>("reactifact.runs");
    private static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>("reactifact.run.duration", "ms");
    private static readonly Counter<long> ErrorsCounter = Meter.CreateCounter<long>("reactifact.errors");
    private static readonly Histogram<double> NodeDuration = Meter.CreateHistogram<double>("reactifact.node.duration", "ms");
    private static readonly Counter<long> LlmCallsCounter = Meter.CreateCounter<long>("reactifact.llm.calls");
    private static readonly Histogram<double> LlmDuration = Meter.CreateHistogram<double>("reactifact.llm.duration", "ms");
    private static readonly Counter<long> LlmTokensCounter = Meter.CreateCounter<long>("reactifact.llm.tokens");
    private static readonly Counter<long> ToolCallsCounter = Meter.CreateCounter<long>("reactifact.tool.calls");
    private static readonly Histogram<double> ToolDuration = Meter.CreateHistogram<double>("reactifact.tool.duration", "ms");

    /// <summary>Records run-level metrics (tags: flow, outcome).</summary>
    public static void RecordRunCompleted(string flow, RunOutcome outcome, double durationMs, int runs, int errors)
    {
        var tags = new TagList
        {
            { "reactifact.flow", flow },
            { "reactifact.outcome", outcome.ToString().ToLowerInvariant() },
        };
        RunsCounter.Add(1, tags);
        RunDuration.Record(durationMs, tags);
        if (errors > 0)
        {
            ErrorsCounter.Add(errors, tags);
        }
    }

    /// <summary>Records node execution metrics (tags: flow, node, succeeded, isolated).</summary>
    public static void RecordNodeCompleted(string flow, string node, bool succeeded, double durationMs, bool isolated)
    {
        var tags = new TagList
        {
            { "reactifact.flow", flow },
            { "reactifact.node", node },
            { "reactifact.succeeded", succeeded },
            { "reactifact.isolated", isolated },
        };
        NodeDuration.Record(durationMs, tags);
        if (!succeeded)
        {
            ErrorsCounter.Add(1, tags);
        }
    }

    /// <summary>Records LLM call metrics (tags: provider, model, succeeded).</summary>
    public static void RecordLlmCompleted(string? provider, string? model, bool succeeded, double durationMs,
        long promptTokens, long completionTokens)
    {
        var tags = new TagList
        {
            { "reactifact.provider", provider ?? "" },
            { "reactifact.model", model ?? "" },
            { "reactifact.succeeded", succeeded },
        };
        LlmCallsCounter.Add(1, tags);
        LlmDuration.Record(durationMs, tags);
        LlmTokensCounter.Add(promptTokens + completionTokens, tags);
        if (!succeeded)
        {
            ErrorsCounter.Add(1, tags);
        }
    }

    /// <summary>Records tool call metrics (tags: tool, succeeded, destructive, requires_approval).</summary>
    public static void RecordToolCompleted(string name, bool succeeded, double durationMs, bool destructive,
        bool requiresApproval)
    {
        var tags = new TagList
        {
            { "reactifact.tool", name },
            { "reactifact.succeeded", succeeded },
            { "reactifact.destructive", destructive },
            { "reactifact.requires_approval", requiresApproval },
        };
        ToolCallsCounter.Add(1, tags);
        ToolDuration.Record(durationMs, tags);
        if (!succeeded)
        {
            ErrorsCounter.Add(1, tags);
        }
    }

    /// <summary>Tag with the flow name.</summary>
    public const string FlowTag = "reactifact.flow";

    /// <summary>Tag with the node name.</summary>
    public const string NodeTag = "reactifact.node";

    /// <summary>Tag with the stage name.</summary>
    public const string StageTag = "reactifact.stage";

    /// <summary>Tag with the generation number.</summary>
    public const string GenerationTag = "reactifact.generation";

    /// <summary>Tag with the node priority.</summary>
    public const string PriorityTag = "reactifact.priority";

    /// <summary>Tag with the run outcome.</summary>
    public const string OutcomeTag = "reactifact.outcome";

    /// <summary>Tag with the number of node executions in the run.</summary>
    public const string RunsTag = "reactifact.runs";

    /// <summary>Tag with the number of generations in the run.</summary>
    public const string IterationsTag = "reactifact.iterations";

    /// <summary>Tag with the number of isolated errors in the run.</summary>
    public const string ErrorsTag = "reactifact.errors";

    /// <summary>Tag with the final context hash.</summary>
    public const string HashTag = "reactifact.hash";

    /// <summary>Tag with the number of events in a generation.</summary>
    public const string EventsTag = "reactifact.events";

    /// <summary>Tag with the number of scheduled work items in a generation.</summary>
    public const string ScheduledTag = "reactifact.scheduled";

    /// <summary>Tag with the number of committed patches in a generation.</summary>
    public const string CommittedTag = "reactifact.committed";

    /// <summary>Tag with the node trigger event type.</summary>
    public const string TriggerTag = "reactifact.trigger.type";

    /// <summary>Tag with the node trigger artifact id.</summary>
    public const string TriggerArtifactTag = "reactifact.trigger.artifact_id";

    /// <summary>Tag with the node output kind.</summary>
    public const string OutputKindTag = "reactifact.output.kind";

    /// <summary>Tag indicating whether a node execution succeeded.</summary>
    public const string SucceededTag = "reactifact.succeeded";

    /// <summary>Tag indicating whether a failed node was isolated.</summary>
    public const string IsolatedTag = "reactifact.isolated";

    /// <summary>Tag with an error message, when a node or run failed.</summary>
    public const string ErrorTag = "reactifact.error";
}
