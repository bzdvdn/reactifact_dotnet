using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.Json;

namespace Reactifact;

internal sealed class WorkItem(
    CompiledNode node,
    ArtifactEvent trigger,
    ResolvedInputs inputs,
    AmbiguousJoinError? joinError = null)
{
    public CompiledNode Node { get; } = node;
    public ArtifactEvent Trigger { get; } = trigger;
    public ResolvedInputs Inputs { get; } = inputs;
    public AmbiguousJoinError? JoinError { get; } = joinError;
}

internal sealed class NodeExecution
{
    public required WorkItem Item { get; init; }
    public NodeContext? Context { get; init; }
    public NodeOutput? Output { get; init; }
    public Effects? Effects { get; init; }
    public Exception? Error { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public TimeSpan Duration { get; init; }
    public bool Succeeded => Error is null;
}

/// <summary>
/// The reactive runtime: generations drain events, match nodes, execute them
/// against one snapshot, then commit their patches in deterministic work order.
/// </summary>
internal sealed partial class Runtime(
    CompiledFlow pipeline,
    RunConfig config,
    RuntimeResources? resources = null,
    ResourceContext? resourceContext = null)
{
    // A slow or wedged trace store must not keep a completed run from returning.

    public async Task<RunStats> RunAsync(Context context, Budget? budget = null, int? maxIterations = null,
        CancellationToken cancellationToken = default, IProgress<ProgressEvent>? progress = null)
    {
        budget ??= config.Budget;
        budget.Validate();
        var limit = maxIterations ?? budget.MaxIterations ?? config.MaxIterations;
        if (limit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be >= 0");
        }
        var clock = Stopwatch.StartNew();
        var duration = budget.MaxDuration;
        using var timeout = duration is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;
        if (timeout is not null)
        {
            timeout.CancelAfter(duration!.Value);
        }
        var runId = "run:" + Guid.NewGuid().ToString("N")[..16];
        var sessionId = resourceContext?.SessionId ?? "";
        var contextFields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["run_id"] = runId };
        if (!string.IsNullOrEmpty(sessionId))
        {
            contextFields["session_id"] = sessionId;
        }
        using var runLogScope = LogContext.Bind(contextFields);
        using var runActivity = ReactifactTelemetry.Source.StartActivity("reactifact.run");
        runActivity?.SetTag(ReactifactTelemetry.FlowTag, pipeline.Name);
        var collector = config.Traces ? new TraceCollector(pipeline.Name, context.TimeProvider.GetUtcNow(), runId, config.MaxOperationsPerSpan) : null;
        var effectiveResources = resources ?? config.Resources ?? new RuntimeResources(config.Services);
        var usage = new UsageTracker();
        using var runScope = effectiveResources.BeginRun(budget, usage);
        var state = new TurnState
        {
            Context = context,
            Budget = budget,
            MaxIterations = limit,
            Clock = clock,
            Token = timeout?.Token ?? cancellationToken,
            Isolating = config.IsolateErrors,
            MaxConcurrency = Math.Max(1, config.MaxConcurrency),
            Trace = collector,
            Progress = progress ?? config.Progress,
            Resources = effectiveResources,
            Dispatcher = config.Dispatcher,
            OutboxRetry = config.OutboxRetry,
            OnDispatchError = config.OnDispatchError,
            Usage = usage,
            RunId = runId,
        };
        var runLogger = ReactifactLog.CreateLogger(state.Resources, "Reactifact.Runtime");
        if (budget.MaxCost is not null && state.Resources.Pricer is null)
        {
            runLogger.LogWarning(
                "budget max_cost={MaxCost} is set but RuntimeResources.Pricer is null; cost is not tracked and the limit is inert",
                budget.MaxCost);
        }
        if (state.QuotaExceeded())
        {
            return state.ToStats();
        }
        runLogger.LogInformation(
            "run started flow={Flow} max_iterations={MaxIterations} max_runs={MaxRuns}",
            pipeline.Name, state.MaxIterations, budget.MaxRuns);
        Report(state, new ProgressEvent
        {
            Kind = ProgressKind.RunStarted,
            Flow = pipeline.Name,
            Timestamp = state.Context.TimeProvider.GetUtcNow(),
        });
        try
        {
            try
            {
                BridgeResolvedQuestions(context);
                if (pipeline.HasStages)
                {
                    await RunStagedAsync(state).ConfigureAwait(false);
                }
                else
                {
                    await RunFlatAsync(state).ConfigureAwait(false);
                }
                var hadPendingActions = state.Dispatcher is not null && context.PendingActions().Count > 0;
                await DrainOutboxAsync(state, context).ConfigureAwait(false);
                if (hadPendingActions && context.PendingEvents.Count > 0 && state.Outcome == RunOutcome.Completed)
                {
                    if (pipeline.HasStages)
                    {
                        await RunStagedAsync(state).ConfigureAwait(false);
                    }
                    else
                    {
                        await RunFlatAsync(state).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (timeout is not null && timeout.IsCancellationRequested &&
                                                       !cancellationToken.IsCancellationRequested)
            {
                state.Outcome = RunOutcome.BudgetTimeExceeded;
            }
            var stats = state.ToStats();
            if (collector is not null)
            {
                var trace = collector.Build(stats, ContextHashing.ContextHash(context));
                if (state.Resources.Redactor is { } redactor)
                {
                    trace = TraceRedaction.Apply(trace, redactor);
                }
                if (resourceContext is not null)
                {
                    trace = trace with { SessionId = resourceContext.SessionId };
                    if (!string.IsNullOrWhiteSpace(resourceContext.OwnerId))
                    {
                        trace = trace with { OwnerId = resourceContext.OwnerId };
                    }
                    if (resourceContext.Request.TryGetValue("scope", out var scope) && scope is not null)
                    {
                        trace = trace with { Scope = scope.ToString() ?? "" };
                    }
                    trace = ApplyTraceRequest(trace, resourceContext.Request);
                }
                stats.Trace = trace;
                if (config.TraceStore is { } store)
                {
                    using var saveTimeout = new CancellationTokenSource(config.TraceSaveTimeout);
                    await TrySaveTraceAsync(store, trace, runLogger, saveTimeout.Token).ConfigureAwait(false);
                }
                if (config.TraceExporters.Count > 0)
                {
                    using var exportTimeout = new CancellationTokenSource(config.TraceSaveTimeout);
                    await TryExportTraceAsync(
                        config.TraceExporters, trace, runLogger, exportTimeout.Token).ConfigureAwait(false);
                }
            }
            var hash = stats.Trace?.Hash ?? ContextHashing.ContextHash(context);
            ReactifactTelemetry.RecordRunCompleted(
                pipeline.Name, stats.Outcome, stats.Duration.TotalMilliseconds, stats.Runs, stats.Errors);
            runActivity?.SetTag(ReactifactTelemetry.OutcomeTag, stats.Outcome.ToString());
            runActivity?.SetTag(ReactifactTelemetry.RunsTag, stats.Runs);
            runActivity?.SetTag(ReactifactTelemetry.IterationsTag, stats.Iterations);
            runActivity?.SetTag(ReactifactTelemetry.ErrorsTag, stats.Errors);
            runActivity?.SetTag(ReactifactTelemetry.HashTag, hash);
            if (stats.Outcome != RunOutcome.Completed)
            {
                runActivity?.SetStatus(ActivityStatusCode.Error, stats.Outcome.ToString());
            }
            if (stats.Outcome == RunOutcome.Completed)
            {
                runLogger.LogInformation(
                    "run completed flow={Flow} outcome={Outcome} runs={Runs} iterations={Iterations} errors={Errors} duration_ms={DurationMs} hash={Hash}",
                    pipeline.Name, stats.Outcome, stats.Runs, stats.Iterations, stats.Errors,
                    stats.Duration.TotalMilliseconds, hash);
            }
            else
            {
                runLogger.LogWarning(
                    "run stopped flow={Flow} outcome={Outcome} runs={Runs} iterations={Iterations} errors={Errors} duration_ms={DurationMs} hash={Hash}",
                    pipeline.Name, stats.Outcome, stats.Runs, stats.Iterations, stats.Errors,
                    stats.Duration.TotalMilliseconds, hash);
            }
            Report(state, new ProgressEvent
            {
                Kind = ProgressKind.RunCompleted,
                Flow = pipeline.Name,
                Succeeded = stats.Outcome == RunOutcome.Completed,
                Hash = hash,
                Message = stats.Outcome.ToString(),
                Timestamp = state.Context.TimeProvider.GetUtcNow(),
            });
            return stats;
        }
        catch (Exception ex)
        {
            runLogger.LogError(ex, "run failed flow={Flow}", pipeline.Name);
            runActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            runActivity?.SetTag(ReactifactTelemetry.ErrorTag, ex.Message);
            Report(state, new ProgressEvent
            {
                Kind = ProgressKind.RunCompleted,
                Flow = pipeline.Name,
                Succeeded = false,
                Error = ex.Message,
                Timestamp = state.Context.TimeProvider.GetUtcNow(),
            });
            throw;
        }
    }

    private static RunTrace ApplyTraceRequest(RunTrace trace, IReadOnlyDictionary<string, object?> request)
    {
        var branch = ReadString(request, "branch");
        var parent = ReadString(request, "parent_run_id");
        Dictionary<string, string>? metadata = null;
        if (request.TryGetValue("trace_metadata", out var nested) && nested is System.Collections.IEnumerable entries && nested is not string)
        {
            foreach (var item in entries)
            {
                if (item is KeyValuePair<string, object?> pair)
                {
                    SetMetadata(pair.Key, pair.Value);
                }
                else if (item is KeyValuePair<string, string> typed)
                {
                    SetMetadata(typed.Key, typed.Value);
                }
            }
        }
        if (request.TryGetValue("metadata", out var rawMetadata) && rawMetadata is IEnumerable<KeyValuePair<string, string>> strings)
        {
            foreach (var pair in strings)
            {
                SetMetadata(pair.Key, pair.Value);
            }
        }
        if (branch is not null)
        {
            trace = trace with { Branch = branch };
        }
        if (parent is not null)
        {
            trace = trace with { ParentRunId = parent };
        }
        if (metadata is { Count: > 0 })
        {
            var merged = new Dictionary<string, string>(trace.Metadata, StringComparer.Ordinal);
            foreach (var pair in metadata)
            {
                merged[pair.Key] = pair.Value;
            }
            trace = trace with { Metadata = merged };
        }
        return trace;

        void SetMetadata(string key, object? value)
        {
            if (value is null || key.Length == 0)
            {
                return;
            }
            var text = value.ToString() ?? "";
            if (key == "branch" && branch is null)
            {
                branch = text;
                return;
            }
            if (key == "parent_run_id" && parent is null)
            {
                parent = text;
                return;
            }
            metadata ??= new Dictionary<string, string>(StringComparer.Ordinal);
            metadata[key] = text;
        }
    }

    private static string? ReadString(IReadOnlyDictionary<string, object?> request, string key) =>
        request.TryGetValue(key, out var value) && value is not null ? value.ToString() : null;

    private static async ValueTask TrySaveTraceAsync(
        ITraceStore store,
        RunTrace trace,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            if (store is IAsyncTraceStore asyncStore)
            {
                await asyncStore.SaveAsync(trace, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Task.Run(() => store.Save(trace), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Observability is best-effort and must never break the run,
            // but persistence failures must stay visible to operators.
            logger.LogWarning(ex, "trace store save failed trace_id={TraceId}", trace.Id);
        }
    }

    private static async ValueTask TryExportTraceAsync(
        IReadOnlyList<ITraceExporter> exporters,
        RunTrace trace,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        foreach (var exporter in exporters)
        {
            try
            {
                await exporter.ExportAsync(trace, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("trace export timed out trace_id={TraceId}", trace.Id);
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "trace export failed trace_id={TraceId}", trace.Id);
            }
        }
    }

    private static void Report(TurnState state, ProgressEvent progressEvent)
    {
        var progress = state.Progress;
        if (progress is null)
        {
            return;
        }
        try
        {
            progress.Report(progressEvent);
        }
        catch (Exception)
        {
            // Observability is best-effort and must never break the run.
        }
    }

    // ------------------------------------------------------------ flat mode

    private async Task RunFlatAsync(TurnState state)
    {
        var context = state.Context;
        while (true)
        {
            if (state.Token.IsCancellationRequested)
            {
                state.Outcome = RunOutcome.BudgetTimeExceeded;
                break;
            }
            if (context.PendingEvents.Count == 0)
            {
                break; // quiescence
            }
            if (state.BudgetExhausted())
            {
                break;
            }
            if (state.Iterations >= state.MaxIterations)
            {
                state.Outcome = RunOutcome.IterationsExhausted;
                break;
            }
            state.Iterations++;
            var events = context.DrainEvents();
            int runs;
            try
            {
                runs = await RunGenerationAsync(state, context, pipeline.Nodes, events)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AmbiguousJoinError or
                                       NodeExecutionException { InnerException: AmbiguousJoinError })
            {
                // An ambiguous join aborts before commit; restore the drained
                // events so the same Context can be retried with an explicit
                // duplicate policy.
                context.ReplaceEvents(events.Concat(context.PendingEvents));
                throw;
            }
            if (runs == 0)
            {
                break; // no matching work or budget cut
            }
        }
    }

    // ----------------------------------------------------------- staged mode

    private async Task RunStagedAsync(TurnState state)
    {
        var context = state.Context;
        var baseline = context.ListAll().ToDictionary(a => a.Id, a => a.Version, StringComparer.Ordinal);
        var turnIds = context.PendingEvents.Select(e => e.ArtifactId)
            .ToHashSet(StringComparer.Ordinal);
        var stages = pipeline.Stages;
        var index = 0;
        var reentered = false;
        while (index < stages.Count)
        {
            if (state.Token.IsCancellationRequested)
            {
                state.Outcome = RunOutcome.BudgetTimeExceeded;
                break;
            }
            if (state.BudgetExhausted())
            {
                if (context.PendingEvents.Count == 0)
                {
                    state.Outcome = RunOutcome.Completed;
                }
                break;
            }
            if (state.Iterations >= state.MaxIterations)
            {
                if (context.PendingEvents.Count > 0)
                {
                    state.Outcome = RunOutcome.IterationsExhausted;
                }
                break;
            }
            await RunStageAsync(state, stages[index], baseline, turnIds, syntheticWake: !reentered)
                .ConfigureAwait(false);
            if (state.Outcome != RunOutcome.Completed)
            {
                break;
            }
            if (state.Iterations >= state.MaxIterations && context.PendingEvents.Count > 0)
            {
                state.Outcome = RunOutcome.IterationsExhausted;
                break;
            }
            var reopened = FindReopen(stages, index, context);
            if (reopened is not null)
            {
                index = reopened.Value;
                reentered = true;
                continue;
            }
            index++;
            reentered = false;
        }
        if (state.Outcome == RunOutcome.Completed &&
            state.Iterations >= state.MaxIterations &&
            context.PendingEvents.Count > 0)
        {
            state.Outcome = RunOutcome.IterationsExhausted;
        }
    }

    private async Task RunStageAsync(TurnState state, CompiledStage stage,
        Dictionary<string, int> baseline, HashSet<string> turnIds, bool syntheticWake)
    {
        var context = state.Context;
        var startup = syntheticWake ? BuildWakeEvents(state, stage, baseline, turnIds) : [];
        var first = true;
        while (true)
        {
            if (state.Token.IsCancellationRequested)
            {
                state.Outcome = RunOutcome.BudgetTimeExceeded;
                break;
            }
            if (state.Outcome != RunOutcome.Completed)
            {
                break;
            }
            if (state.BudgetExhausted())
            {
                break;
            }
            if (state.Iterations >= state.MaxIterations)
            {
                break;
            }
            var pending = context.TakeEvents(evt => StageMatchesEvent(stage, evt, context));
            var events = first ? MergeEvents(startup, pending) : pending;
            first = false;
            if (events.Count == 0)
            {
                break;
            }
            state.Iterations++;
            try
            {
                await RunGenerationAsync(state, context, stage.Nodes, events).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AmbiguousJoinError or
                                       NodeExecutionException { InnerException: AmbiguousJoinError })
            {
                // Restore events consumed from the context so a same-Context
                // retry with an explicit duplicate policy can replay the stage.
                context.ReplaceEvents(pending.Concat(context.PendingEvents));
                throw;
            }
        }
    }

    private List<ArtifactEvent> BuildWakeEvents(TurnState state, CompiledStage stage,
        Dictionary<string, int> baseline, HashSet<string> turnIds)
    {
        if (stage.Wake == StageWake.Events)
        {
            return [];
        }
        var context = state.Context;
        var pendingIds = context.PendingEvents.Select(e => e.ArtifactId)
            .ToHashSet(StringComparer.Ordinal);
        var events = new List<ArtifactEvent>();
        var seen = new HashSet<(string Id, Type Type)>();
        foreach (var node in stage.Nodes)
        {
            foreach (var binding in node.Bindings.Where(b => b.Value.IsTrigger))
            {
                foreach (var port in LeafPorts(binding.Value))
                {
                    foreach (var artifact in context.List(port.State.ArtifactType, port.State.IncludeSubclasses))
                    {
                        if (!port.MatchesArtifact(artifact) || pendingIds.Contains(artifact.Id))
                        {
                            continue;
                        }
                        if (stage.Wake == StageWake.Turn && !WasTouched(artifact, baseline, turnIds))
                        {
                            continue;
                        }
                        var eventType = port.CanWakeOn(EventType.ArtifactCreated)
                            ? EventType.ArtifactCreated
                            : port.CanWakeOn(EventType.ArtifactUpdated)
                                ? EventType.ArtifactUpdated
                                : (EventType?)null;
                        if (eventType is null)
                        {
                            continue;
                        }
                        var evt = new ArtifactEvent(eventType.Value, artifact.DataType, artifact.Id);
                        if (!node.MatchesEvent(evt, context) || !seen.Add((artifact.Id, artifact.DataType)))
                        {
                            continue;
                        }
                        events.Add(evt);
                    }
                }
            }
        }
        return events;
    }

    private static IEnumerable<Port> LeafPorts(Port port) =>
        port.State.AnyOfPorts is { } ports ? ports.SelectMany(LeafPorts) : [port];

    private static bool WasTouched(IArtifact artifact, Dictionary<string, int> baseline,
        HashSet<string> turnIds) =>
        !baseline.TryGetValue(artifact.Id, out var version) ||
        version != artifact.Version ||
        turnIds.Contains(artifact.Id);

    private static bool StageMatchesEvent(CompiledStage stage, ArtifactEvent evt, Context context) =>
        stage.Nodes.Any(node => node.MatchesEvent(evt, context));

    private static int? FindReopen(IReadOnlyList<CompiledStage> stages, int currentIndex, Context context)
    {
        for (var i = 0; i < currentIndex; i++)
        {
            if (stages[i].Reopen &&
                context.PendingEvents.Any(evt => StageMatchesEvent(stages[i], evt, context)))
            {
                return i;
            }
        }
        return null;
    }

    private static List<ArtifactEvent> MergeEvents(
        IReadOnlyList<ArtifactEvent> first, IReadOnlyList<ArtifactEvent> second)
    {
        var seen = new HashSet<(string Id, EventType Type)>();
        var merged = new List<ArtifactEvent>();
        foreach (var evt in first.Concat(second))
        {
            if (seen.Add((evt.ArtifactId, evt.Type)))
            {
                merged.Add(evt);
            }
        }
        return merged;
    }

}
