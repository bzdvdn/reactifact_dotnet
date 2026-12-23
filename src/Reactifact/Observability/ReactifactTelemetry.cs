using System.Diagnostics;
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

    private static readonly AsyncLocal<ActiveNodeInfo?> ActiveNode = new();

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
