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
internal sealed class Runtime(
    CompiledFlow pipeline,
    RunConfig config,
    RuntimeResources? resources = null,
    ResourceContext? resourceContext = null)
{
    public async Task<RunStats> RunAsync(Context context, Budget? budget = null, int? maxIterations = null,
        CancellationToken cancellationToken = default, IProgress<ProgressEvent>? progress = null)
    {
        budget ??= config.Budget;
        var limit = maxIterations ?? budget.MaxIterations ?? config.MaxIterations;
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
        var collector = config.Traces ? new TraceCollector(pipeline.Name, DateTimeOffset.UtcNow, runId) : null;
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
            Timestamp = DateTimeOffset.UtcNow,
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
                    await TrySaveTraceAsync(store, trace, runLogger, CancellationToken.None).ConfigureAwait(false);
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
                Timestamp = DateTimeOffset.UtcNow,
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
                Timestamp = DateTimeOffset.UtcNow,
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
                store.Save(trace);
            }
        }
        catch (Exception ex)
        {
            // Observability is best-effort and must never break the run,
            // but persistence failures must stay visible to operators.
            logger.LogWarning(ex, "trace store save failed trace_id={TraceId}", trace.Id);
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

    // --------------------------------------------------------- generation

    private async Task<int> RunGenerationAsync(TurnState state, Context context,
        IReadOnlyList<CompiledNode> nodes, IReadOnlyList<ArtifactEvent> events)
    {
        using var generationScope = LogContext.Bind("generation", state.Iterations);
        var logger = ReactifactLog.CreateLogger(state.Resources, "Reactifact.Runtime");
        logger.LogDebug("generation started generation={Generation} events={Events} nodes={Nodes}",
            state.Iterations, events.Count, nodes.Count);
        using var generationActivity = ReactifactTelemetry.Source.StartActivity("reactifact.generation");
        generationActivity?.SetTag(ReactifactTelemetry.FlowTag, pipeline.Name);
        generationActivity?.SetTag(ReactifactTelemetry.GenerationTag, state.Iterations);
        Report(state, new ProgressEvent
        {
            Kind = ProgressKind.GenerationStarted,
            Flow = pipeline.Name,
            Generation = state.Iterations,
            Timestamp = DateTimeOffset.UtcNow,
        });
        var generationClock = Stopwatch.StartNew();
        var work = MatchEvents(context, events, nodes, state.RunId, state.Iterations);
        if (work.Count == 0)
        {
            FinishGeneration(0, 0);
            return 0;
        }
        if (state.Budget.MaxRuns is { } maxRuns)
        {
            var remaining = maxRuns - state.Runs;
            if (remaining <= 0)
            {
                state.Outcome = RunOutcome.BudgetRunsExceeded;
                FinishGeneration(0, 0);
                return 0;
            }
            if (work.Count > remaining)
            {
                work = work.Take(remaining).ToList();
            }
        }

        var executions = await ExecuteGenerationInScopeAsync(state, work).ConfigureAwait(false);
        // Build every patch against the snapshot first: validation failures abort
        // the generation before any state transition is committed.
        var patches = new Patch?[executions.Count];
        for (var i = 0; i < executions.Count; i++)
        {
            if (!executions[i].Succeeded)
            {
                continue;
            }
            try
            {
                var patch = BuildPatch(executions[i], context, state.Resources);
                EnforceAuthorization(patch, state.Resources, context);
                patch = ApplyGuardrails(patch, state.Resources.Guardrails, context, state.Resources);
                patches[i] = ApplyExpectations(executions[i], patch, context, state, logger);
            }
            catch (ExpectationViolation ex) when (state.Isolating)
            {
                Interlocked.Increment(ref state.Errors);
                logger.LogWarning(ex, "expectation blocked node={Node} isolated=true", executions[i].Item.Node.Name);
                executions[i] = WithError(executions[i], ex);
                patches[i] = null;
            }
            catch (GuardrailViolation) when (state.Isolating)
            {
                Interlocked.Increment(ref state.Errors);
                patches[i] = null;
            }
        }
        var writes = new IReadOnlyList<string>?[executions.Count];
        var committed = 0;
        var commits = context.ApplyPatches(patches);
        for (var i = 0; i < executions.Count; i++)
        {
            if (commits[i] is { } commit)
            {
                committed++;
                writes[i] = commit.Writes;
            }
        }
        state.Runs += executions.Count;
        await DrainOutboxAsync(state, context).ConfigureAwait(false);
        var spans = state.Trace is null ? null : new List<NodeSpan>(executions.Count);
        for (var i = 0; i < executions.Count; i++)
        {
            var execution = executions[i];
            var node = execution.Item.Node;
            var nodeWrites = writes[i];
            var wasCommitted = nodeWrites is { Count: > 0 };
            var trigger = execution.Item.Trigger;
            spans?.Add(new NodeSpan
            {
                Generation = state.Iterations,
                Index = i,
                Node = node.Name,
                Stage = node.Stage?.Name,
                Priority = node.Priority,
                Trigger = ToTraceEvent(trigger),
                EventArtifactType = ArtifactTypes.IdOf(trigger.ArtifactType),
                EventArtifactId = trigger.ArtifactId,
                Contract = ToContract(node),
                Reads = ToReads(execution.Item.Inputs, context),
                Writes = nodeWrites ?? Array.Empty<string>(),
                WriteRefs = ToWriteRefs(nodeWrites, patches[i], context),
                Relations = ToRelations(patches[i], context),
                Committed = wasCommitted,
                Succeeded = execution.Succeeded,
                Isolated = !execution.Succeeded && state.Isolating,
                Error = execution.Error?.Message,
                OutputKind = execution.Output?.Kind.ToString(),
                StartedAt = execution.StartedAt,
                DurationMs = execution.Duration.TotalMilliseconds,
            });
            Report(state, new ProgressEvent
            {
                Kind = ProgressKind.NodeCompleted,
                Flow = pipeline.Name,
                Generation = state.Iterations,
                Node = node.Name,
                Stage = node.Stage?.Name,
                Succeeded = execution.Succeeded,
                Committed = wasCommitted,
                Error = execution.Error?.Message,
                Message = execution.Succeeded ? (wasCommitted ? "committed" : "no-op") : "failed",
                Timestamp = DateTimeOffset.UtcNow,
            });
        }
        if (spans is not null)
        {
            state.Trace!.AddSpans(spans);
        }
        foreach (var execution in executions)
        {
            var writesCount = execution.Effects?.Operations.Count ?? 0;
            logger.LogDebug(
                "node completed node={Node} succeeded={Succeeded} output_kind={OutputKind} writes={Writes} duration_ms={DurationMs}",
                execution.Item.Node.Name, execution.Succeeded, execution.Output?.Kind.ToString(),
                writesCount, execution.Duration.TotalMilliseconds);
        }
        FinishGeneration(work.Count, committed);
        return executions.Count;

        void FinishGeneration(int scheduled, int committedCount)
        {
            logger.LogDebug(
                "generation completed generation={Generation} scheduled={Scheduled} committed={Committed} duration_ms={DurationMs}",
                state.Iterations, scheduled, committedCount, generationClock.Elapsed.TotalMilliseconds);
            RecordGeneration(state, events, scheduled, committedCount, generationClock);
            generationActivity?.SetTag(ReactifactTelemetry.EventsTag, events.Count);
            generationActivity?.SetTag(ReactifactTelemetry.ScheduledTag, scheduled);
            generationActivity?.SetTag(ReactifactTelemetry.CommittedTag, committedCount);
            Report(state, new ProgressEvent
            {
                Kind = ProgressKind.GenerationCompleted,
                Flow = pipeline.Name,
                Generation = state.Iterations,
                Message = $"scheduled={scheduled}, committed={committedCount}",
                Timestamp = DateTimeOffset.UtcNow,
            });
        }
    }

    private static void RecordGeneration(TurnState state, IReadOnlyList<ArtifactEvent> events,
        int scheduled, int committed, Stopwatch clock)
    {
        state.Trace?.AddGeneration(new GenerationTrace
        {
            Index = state.Iterations,
            Events = events.Select(ToTraceEvent).ToArray(),
            Scheduled = scheduled,
            Committed = committed,
            DurationMs = clock.Elapsed.TotalMilliseconds,
        });
    }

    private static TraceEvent ToTraceEvent(ArtifactEvent evt) =>
        new(evt.Type, ArtifactTypes.IdOf(evt.ArtifactType), evt.ArtifactId);

    private static IReadOnlyList<ArtifactRef> ToReads(ResolvedInputs inputs, Context context)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var refs = new List<ArtifactRef>();
        foreach (var artifact in inputs.Map.Values.SelectMany(list => list))
        {
            if (seen.Add(artifact.Id))
            {
                refs.Add(ToRef(artifact, "read"));
            }
        }
        return refs;
    }

    private static ArtifactRef ToRef(IArtifact artifact, string opType) => new(
        artifact.Id,
        ArtifactTypes.IdOf(artifact.DataType))
    {
        Version = artifact.Version,
        OpType = opType,
        Data = PreviewData(artifact),
    };

    private static string PreviewData(IArtifact artifact)
    {
        const int maxChars = 4000;
        try
        {
            var json = JsonSerializer.Serialize(artifact.Data, artifact.DataType, JsonDefaults.Options);
            return json.Length <= maxChars ? json : json[..maxChars] + "…";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static IReadOnlyList<ArtifactRef> ToWriteRefs(
        IReadOnlyList<string>? writes,
        Patch? patch,
        Context context)
    {
        if (writes is not { Count: > 0 })
        {
            return [];
        }
        var opTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (patch is not null)
        {
            foreach (var operation in patch.Operations)
            {
                switch (operation)
                {
                    case CreateOperation create:
                        opTypes[create.Id] = "create";
                        break;
                    case UpdateOperation update:
                        opTypes[update.Id] = "update";
                        break;
                    case DeleteOperation delete:
                        opTypes[delete.Id] = "delete";
                        break;
                }
            }
        }
        var refs = new List<ArtifactRef>(writes.Count);
        foreach (var id in writes)
        {
            var artifact = context.Get(id) ?? context.LastDeleted(id);
            if (artifact is null)
            {
                continue;
            }
            refs.Add(ToRef(artifact, opTypes.TryGetValue(id, out var op) ? op : "write"));
        }
        return refs;
    }

    private static IReadOnlyList<TraceRelation> ToRelations(Patch? patch, Context context)
    {
        if (patch is null)
        {
            return [];
        }
        var relations = new List<TraceRelation>();
        foreach (var operation in patch.Operations)
        {
            if (operation is not LinkOperation link)
            {
                continue;
            }
            var source = context.Get(link.SourceId) ?? context.LastDeleted(link.SourceId);
            var target = context.Get(link.TargetId) ?? context.LastDeleted(link.TargetId);
            relations.Add(new TraceRelation(
                link.SourceId,
                source is null ? "" : ArtifactTypes.IdOf(source.DataType),
                link.Relation,
                link.TargetId,
                target is null ? "" : ArtifactTypes.IdOf(target.DataType)));
        }
        return relations;
    }

    private static NodeContractTrace ToContract(CompiledNode node)
    {
        var consumes = node.Bindings
            .SelectMany(binding => binding.Value.State.AnyOfPorts is { } ports
                ? ports.Select(port => port.ArtifactType)
                : [binding.Value.State.ArtifactType])
            .Select(ArtifactTypes.IdOf)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new NodeContractTrace(
            consumes,
            ArtifactTypes.IdOf(node.OutputType),
            [],
            node.Priority);
    }

    private static List<WorkItem> MatchEvents(
        Context context,
        IReadOnlyList<ArtifactEvent> events,
        IReadOnlyList<CompiledNode> nodes,
        string runId,
        int generation)
    {
        var ordered = nodes.OrderBy(n => n.Priority).ToList(); // stable
        var work = new List<WorkItem>();
        var debounced = new Dictionary<CompiledNode, WorkItem>();
        foreach (var evt in events)
        {
            foreach (var node in ordered)
            {
                if (!node.MatchesEvent(evt, context))
                {
                    continue;
                }
                if (!TryMatchJoin(node, evt, context, out var joinGroup, out var joinKey))
                {
                    continue;
                }
                ResolvedInputs inputs;
                AmbiguousJoinError? joinError = null;
                try
                {
                    inputs = node.Resolve(context, evt, joinGroup, joinKey);
                }
                catch (AmbiguousJoinError error)
                {
                    joinError = error.WithContext(
                        agent: node.Name,
                        eventType: EventTypeName(evt.Type),
                        eventArtifactId: evt.ArtifactId,
                        runId: runId,
                        generation: generation,
                        contextVersion: context.Version,
                        contextSha256: ContextHashing.ContextHash(context));
                    inputs = new ResolvedInputs(new Dictionary<string, List<IArtifact>>(StringComparer.Ordinal));
                }
                if (joinError is null && !node.GatePasses(inputs))
                {
                    continue;
                }
                var item = new WorkItem(node, evt, inputs, joinError);
                if (node.IsMatchDebounced(evt, context))
                {
                    debounced[node] = item;
                }
                else
                {
                    work.Add(item);
                }
            }
        }
        work.AddRange(debounced.Values);
        return work.OrderBy(w => w.Node.Priority).ToList(); // stable by priority
    }

    private static string EventTypeName(EventType type) => type switch
    {
        EventType.ArtifactCreated => "artifact_created",
        EventType.ArtifactUpdated => "artifact_updated",
        EventType.ArtifactDeleted => "artifact_deleted",
        EventType.ArtifactStale => "artifact_stale",
        _ => type.ToString(),
    };

    private static bool TryMatchJoin(
        CompiledNode node,
        ArtifactEvent evt,
        Context context,
        out JoinGroup? group,
        out string? key)
    {
        group = null;
        key = null;
        foreach (var binding in node.Bindings)
        {
            var port = binding.Value;
            if (!port.IsTrigger || port.State.Join is not { } join || !port.MatchesEvent(evt, context))
            {
                continue;
            }
            group = join;
            var triggerArtifact = evt.Type == EventType.ArtifactDeleted
                ? context.LastDeleted(evt.ArtifactId)
                : context.Get(evt.ArtifactId);
            if (triggerArtifact is null)
            {
                return false;
            }
            var member = port.State.JoinMember!;
            key = member.Key(triggerArtifact.Data) ?? "";
            foreach (var candidate in join.Members)
            {
                var satisfied = false;
                foreach (var artifact in context.List(
                             candidate.Port.State.ArtifactType,
                             candidate.Port.State.IncludeSubclasses))
                {
                    if (candidate.Port.MatchesArtifact(artifact) &&
                        string.Equals(candidate.Key(artifact.Data) ?? "", key, StringComparison.Ordinal))
                    {
                        satisfied = true;
                        break;
                    }
                }
                if (!satisfied && ReferenceEquals(candidate, member) &&
                    candidate.Port.MatchesArtifact(triggerArtifact) &&
                    string.Equals(candidate.Key(triggerArtifact.Data) ?? "", key, StringComparison.Ordinal))
                {
                    satisfied = true; // the deleted trigger artifact is no longer active
                }
                if (!satisfied)
                {
                    return false;
                }
            }
            return true;
        }
        return true;
    }

    private async Task<List<NodeExecution>> ExecuteGenerationInScopeAsync(TurnState state, List<WorkItem> work)
    {
        using (state.Context.BeginGenerationScope())
        {
            return await ExecuteGenerationAsync(state, work).ConfigureAwait(false);
        }
    }

    private async Task<List<NodeExecution>> ExecuteGenerationAsync(TurnState state, List<WorkItem> work)
    {
        if (state.MaxConcurrency <= 1 || work.Count == 1)
        {
            var sequential = new List<NodeExecution>(work.Count);
            foreach (var item in work)
            {
                var execution = await ExecuteNodeAsync(state, item, state.Token).ConfigureAwait(false);
                if (!execution.Succeeded && !state.Isolating)
                {
                    throw new NodeExecutionException(item.Node.Name, execution.Error!);
                }
                sequential.Add(execution);
            }
            return sequential;
        }

        // Parallel nodes run on the thread pool from the start (so synchronous
        // CPU-bound nodes really overlap). A fail-loud error cancels siblings
        // through the linked token; results stay indexed by work order.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(state.Token);
        using var gate = new SemaphoreSlim(state.MaxConcurrency);
        var results = new NodeExecution?[work.Count];
        var failure = 0;

        async Task RunOne(int index, WorkItem item)
        {
            var acquired = false;
            try
            {
                await gate.WaitAsync(linked.Token).ConfigureAwait(false);
                acquired = true;
                if (linked.IsCancellationRequested)
                {
                    return;
                }
                var execution = await Task
                    .Run(() => ExecuteNodeAsync(state, item, linked.Token), CancellationToken.None)
                    .ConfigureAwait(false);
                results[index] = execution;
                if (!execution.Succeeded && !state.Isolating)
                {
                    Interlocked.Exchange(ref failure, 1);
                    await linked.CancelAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                // cancelled by the turn token, the deadline or a sibling failure
            }
            finally
            {
                if (acquired)
                {
                    gate.Release();
                }
            }
        }

        var tasks = new Task[work.Count];
        for (var i = 0; i < work.Count; i++)
        {
            var index = i;
            tasks[i] = RunOne(index, work[index]);
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (state.Token.IsCancellationRequested)
        {
            throw new OperationCanceledException(state.Token);
        }
        if (Volatile.Read(ref failure) == 1)
        {
            foreach (var result in results)
            {
                if (result is { Succeeded: false } failed)
                {
                    throw new NodeExecutionException(failed.Item.Node.Name, failed.Error!);
                }
            }
        }
        var executions = new List<NodeExecution>(work.Count);
        for (var i = 0; i < results.Length; i++)
        {
            executions.Add(results[i] ?? new NodeExecution
            {
                Item = work[i],
                Error = new OperationCanceledException(linked.Token),
            });
        }
        return executions;
    }

    private async Task<NodeExecution> ExecuteNodeAsync(
        TurnState state, WorkItem item, CancellationToken token)
    {
        var node = item.Node;
        var startedAt = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        using var nodeScope = LogContext.Bind("agent", node.Name);
        var nodeLogger = ReactifactLog.CreateLogger(state.Resources, "Reactifact.Runtime");
        nodeLogger.LogDebug("node started node={Node} priority={Priority} generation={Generation}",
            node.Name, node.Priority, state.Iterations);
        using var nodeActivity = ReactifactTelemetry.Source.StartActivity("reactifact.node");
        nodeActivity?.SetTag(ReactifactTelemetry.FlowTag, pipeline.Name);
        nodeActivity?.SetTag(ReactifactTelemetry.NodeTag, node.Name);
        nodeActivity?.SetTag(ReactifactTelemetry.PriorityTag, node.Priority);
        nodeActivity?.SetTag(ReactifactTelemetry.GenerationTag, state.Iterations);
        if (node.Stage is not null)
        {
            nodeActivity?.SetTag(ReactifactTelemetry.StageTag, node.Stage.Name);
        }
        nodeActivity?.SetTag(ReactifactTelemetry.TriggerTag, item.Trigger.Type.ToString());
        nodeActivity?.SetTag(ReactifactTelemetry.TriggerArtifactTag, item.Trigger.ArtifactId);
        Report(state, new ProgressEvent
        {
            Kind = ProgressKind.NodeStarted,
            Flow = pipeline.Name,
            Generation = state.Iterations,
            Node = node.Name,
            Stage = node.Stage?.Name,
            Timestamp = DateTimeOffset.UtcNow,
        });
        var effects = new Effects(state.Context, data => ReturnId(item.Trigger, state.Resources, data));
        var nodeContext = new NodeContext(
            state.Context, node, item.Trigger, item.Inputs, effects, token, state.Resources,
            progressEvent => Report(state, progressEvent), pipeline.Name, state.Iterations);
        using var traceScope = ReactifactTelemetry.BeginTraceScope(state.Trace, node.Name, state.Iterations);
        try
        {
            state.Resources.RequireAuthorized("run", node.Name);
        }
        catch (AuthorizationError ex)
        {
            nodeLogger.LogWarning(
                "authorization denied action={Action} resource={Resource} principal={Principal}",
                ex.Action, ex.Resource, ex.Principal?.Id ?? "anonymous");
            throw;
        }
        try
        {
            if (item.JoinError is not null)
            {
                throw item.JoinError;
            }
            var output = await node.Spec.Compute(nodeContext).ConfigureAwait(false)
                         ?? throw new InvalidOperationException(
                             $"node '{node.Name}' returned null NodeOutput");
            nodeActivity?.SetTag(ReactifactTelemetry.OutputKindTag, output.Kind.ToString());
            nodeActivity?.SetTag(ReactifactTelemetry.SucceededTag, true);
            ReactifactTelemetry.RecordNodeCompleted(
                pipeline.Name, node.Name, succeeded: true, watch.Elapsed.TotalMilliseconds, isolated: false);
            return new NodeExecution
            {
                Item = item,
                Context = nodeContext,
                Output = output,
                Effects = effects,
                StartedAt = startedAt,
                Duration = watch.Elapsed,
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            nodeLogger.LogWarning(ex, "node failed node={Node} isolated={Isolated}", node.Name, state.Isolating);
            nodeActivity?.SetTag(ReactifactTelemetry.SucceededTag, false);
            nodeActivity?.SetTag(ReactifactTelemetry.IsolatedTag, state.Isolating);
            nodeActivity?.SetTag(ReactifactTelemetry.ErrorTag, ex.Message);
            nodeActivity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            ReactifactTelemetry.RecordNodeCompleted(
                pipeline.Name, node.Name, succeeded: false, watch.Elapsed.TotalMilliseconds, state.Isolating);
            if (state.Isolating)
            {
                Interlocked.Increment(ref state.Errors);
            }
            return new NodeExecution
            {
                Item = item,
                Context = nodeContext,
                Effects = effects,
                Error = ex,
                StartedAt = startedAt,
                Duration = watch.Elapsed,
            };
        }
    }

    // ------------------------------------------------------------- patches

    private static Patch BuildPatch(NodeExecution execution, Context snapshot, RuntimeResources resources)
    {
        var node = execution.Item.Node;
        var output = execution.Output!;
        var inputs = execution.Item.Inputs;
        var patch = new Patch { Author = node.Name };
        foreach (var id in inputs.ArtifactIds.Distinct(StringComparer.Ordinal))
        {
            patch.Reads.Add(id);
        }
        var produced = new List<string>();
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        var createdByOutput = new List<string>();

        foreach (var operation in execution.Effects!.Operations)
        {
            switch (operation)
            {
                case CreateOperation create:
                    if (!create.Unconstrained)
                    {
                        ValidateType(node, create.Data.GetType());
                    }
                    produced.Add(create.Id);
                    break;
                case UpdateOperation update:
                    if (!update.Unconstrained)
                    {
                        ValidateType(node, update.Data.GetType());
                    }
                    produced.Add(update.Id);
                    break;
                case DeleteOperation delete:
                    deleted.Add(delete.Id);
                    break;
            }
            patch.Operations.Add(operation);
        }

        switch (output.Kind)
        {
            case NodeOutputKind.None:
                break;
            case NodeOutputKind.Create:
                {
                    var data = output.Payload!;
                    ValidateType(node, data.GetType());
                    var id = output.ExplicitId ?? ReturnId(execution.Item.Trigger, resources, data);
                    patch.Operations.Add(new CreateOperation(id, data));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Update:
                {
                    var data = output.Payload!;
                    ValidateType(node, data.GetType());
                    var id = output.ExplicitId ?? throw new InvalidOperationException(
                        $"node '{node.Name}': Updated output requires an artifact id");
                    patch.Operations.Add(new UpdateOperation(id, data, output.ExpectedVersion));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Human:
                {
                    var question = output.Question!;
                    var id = output.ExplicitId ?? ReturnId(execution.Item.Trigger, resources, question);
                    patch.Operations.Add(new CreateOperation(id, question));
                    produced.Add(id);
                    createdByOutput.Add(id);
                    break;
                }
            case NodeOutputKind.Delete:
                {
                    var id = output.ExplicitId ?? throw new InvalidOperationException(
                        $"node '{node.Name}': Deleted output requires an artifact id");
                    patch.Operations.Add(new DeleteOperation(id));
                    deleted.Add(id);
                    break;
                }
            case NodeOutputKind.Outbox:
                {
                    var action = output.Action!;
                    var id = output.ExplicitId ?? $"action:{action.IdempotencyKey}";
                    if (snapshot.Get(id) is null)
                    {
                        patch.Operations.Add(new CreateOperation(id, action));
                        produced.Add(id);
                        createdByOutput.Add(id);
                    }
                    break;
                }
        }

        foreach (var id in createdByOutput)
        {
            foreach (var link in output.Links)
            {
                if (link.TargetId != id)
                {
                    patch.Operations.Add(new LinkOperation(id, link.Relation, link.TargetId));
                }
            }
        }

        if (node.Provenance is { } relation)
        {
            foreach (var producedId in produced)
            {
                if (deleted.Contains(producedId))
                {
                    continue;
                }
                foreach (var binding in node.Bindings.Where(b => b.Value.IsTrigger))
                {
                    foreach (var input in inputs.All(binding.Key))
                    {
                        if (input.Id == producedId)
                        {
                            continue;
                        }
                        patch.Operations.Add(new LinkOperation(producedId, relation, input.Id));
                    }
                }
            }
        }
        return patch;
    }

    private static void EnforceAuthorization(Patch patch, RuntimeResources resources, Context context)
    {
        if (resources.Authorizer is null)
        {
            return;
        }
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.Security");
        try
        {
            foreach (var operation in patch.Operations)
            {
                switch (operation)
                {
                    case CreateOperation create:
                        resources.RequireAuthorized("create", create.Data.GetType().Name);
                        break;
                    case UpdateOperation update:
                        resources.RequireAuthorized("update", update.Data.GetType().Name);
                        break;
                    case DeleteOperation delete:
                        var existing = context.Get(delete.Id);
                        resources.RequireAuthorized("delete", existing?.DataType.Name ?? "artifact");
                        break;
                }
            }
        }
        catch (AuthorizationError ex)
        {
            logger.LogWarning(
                "authorization denied action={Action} resource={Resource} principal={Principal}",
                ex.Action, ex.Resource, ex.Principal?.Id ?? "anonymous");
            throw;
        }
    }

    private static Patch ApplyGuardrails(Patch patch, GuardrailPolicy? policy, Context context,
        RuntimeResources resources)
    {
        if (policy is null)
        {
            return patch;
        }
        var logger = ReactifactLog.CreateLogger(resources, "Reactifact.Security");
        for (var index = 0; index < patch.Operations.Count; index++)
        {
            var operation = patch.Operations[index];
            object data;
            if (operation is CreateOperation create)
            {
                data = create.Data;
            }
            else if (operation is UpdateOperation update)
            {
                data = update.Data;
            }
            else
            {
                continue;
            }
            var decision = policy.Evaluate(data, context);
            if (decision.Action == GuardrailAction.Allow)
            {
                continue;
            }
            if (decision.Action == GuardrailAction.Redact)
            {
                logger.LogDebug(
                    "guardrail redacted guardrail={Guardrail} artifact_type={ArtifactType}",
                    decision.Guardrail, data.GetType().Name);
                if (decision.Data is not null)
                {
                    patch.Operations[index] = operation switch
                    {
                        CreateOperation createOp => createOp with { Data = decision.Data },
                        UpdateOperation updateOp => updateOp with { Data = decision.Data },
                        _ => operation,
                    };
                }
                continue;
            }
            if (decision.Action == GuardrailAction.Flag)
            {
                logger.LogWarning(
                    "guardrail flagged guardrail={Guardrail} artifact_type={ArtifactType} reason={Reason}",
                    decision.Guardrail, data.GetType().Name, decision.Reason);
                continue;
            }
            logger.LogWarning(
                "guardrail blocked guardrail={Guardrail} artifact_type={ArtifactType} reason={Reason}",
                decision.Guardrail, data.GetType().Name, decision.Reason);
            throw new GuardrailViolation(
                string.IsNullOrEmpty(decision.Guardrail) ? "guardrail" : decision.Guardrail,
                decision.Reason,
                data.GetType().Name);
        }
        return patch;
    }

    private static Patch ApplyExpectations(
        NodeExecution execution,
        Patch patch,
        Context context,
        TurnState state,
        ILogger logger)
    {
        var node = execution.Item.Node;
        if (node.Expectations.Count == 0)
        {
            return patch;
        }
        var produced = new List<(string Id, object Data)>();
        foreach (var operation in patch.Operations)
        {
            if (operation is CreateOperation create && create.Data is not ExpectationResult)
            {
                produced.Add((create.Id, create.Data));
            }
            else if (operation is UpdateOperation update && update.Data is not ExpectationResult)
            {
                produced.Add((update.Id, update.Data));
            }
        }
        foreach (var expectation in node.Expectations)
        {
            foreach (var (artifactId, data) in produced)
            {
                var existing = context.Get(artifactId);
                var version = existing is null ? 1 : existing.Version + 1;
                var result = Expectations.Evaluate(
                    expectation,
                    data,
                    artifactId,
                    data.GetType().Name,
                    version,
                    node.ExpectationManifestSha256);
                if (result is null || result.Passed)
                {
                    continue;
                }
                var action = node.OnExpectationViolation == ExpectationAction.Block ? "block" : "flag";
                logger.LogWarning(
                    "expectation failed node={Node} expectation_id={ExpectationId} artifact_id={ArtifactId} action={Action} message={Message}",
                    node.Name, result.ExpectationId, result.ArtifactId, action, result.Message);
                state.Trace?.AddDecision(new TraceDecision
                {
                    Kind = "expectation_failed",
                    Agent = node.Name,
                    Step = node.Name,
                    Reason = result.Message,
                    Detail = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["expectation_id"] = result.ExpectationId,
                        ["artifact_id"] = result.ArtifactId,
                        ["artifact_type"] = result.ArtifactType,
                        ["op"] = Expectations.ToWireValue(result.Op),
                        ["field"] = result.Field,
                        ["action"] = action,
                        ["manifest_sha256"] = result.ManifestSha256,
                    },
                });
                if (node.OnExpectationViolation == ExpectationAction.Block)
                {
                    throw new ExpectationViolation(result);
                }
                var resultId = $"expectation-result:{node.Name}:{result.ExpectationId}:{result.ArtifactId}:{result.ArtifactVersion}";
                if (context.Get(resultId) is null &&
                    !patch.Operations.OfType<CreateOperation>().Any(op => op.Id == resultId))
                {
                    patch.Operations.Add(new CreateOperation(resultId, result));
                }
            }
        }
        return patch;
    }

    private static NodeExecution WithError(NodeExecution execution, Exception error) => new()
    {
        Item = execution.Item,
        Context = execution.Context,
        Output = execution.Output,
        Effects = execution.Effects,
        Error = error,
        StartedAt = execution.StartedAt,
        Duration = execution.Duration,
    };

    private static void ValidateType(CompiledNode node, Type dataType)
    {
        if (dataType == typeof(PendingQuestion) || dataType == typeof(Deletion) ||
            dataType == typeof(PendingAction))
        {
            return;
        }
        if (node.OutputType.IsAssignableFrom(dataType))
        {
            return;
        }
        throw new InvalidOperationException(
            $"node '{node.Name}' produces {node.OutputType.Name}, but returned {dataType.Name}");
    }

    private static async Task DrainOutboxAsync(TurnState state, Context context)
    {
        var dispatcher = state.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }
        var logger = ReactifactLog.CreateLogger(state.Resources, "Reactifact.Outbox");
        var retry = state.OutboxRetry ?? new OutboxRetryPolicy();
        var maxAttempts = Math.Max(1, retry.MaxAttempts);
        var pending = context.PendingActions();
        foreach (var original in pending)
        {
            var action = original;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    await dispatcher.DispatchAsync(action, state.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (state.Token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (attempt < maxAttempts)
                    {
                        logger.LogWarning(ex,
                            "outbox dispatch failed action={ActionId} kind={Kind} attempt={Attempt} retrying=true",
                            action.Id, action.Data.Kind, attempt);
                        action = MarkAction(context, action, ActionStatus.Pending, ex.Message, incrementAttempt: true);
                        var delay = retry.DelayBeforeRetry(attempt);
                        if (delay > TimeSpan.Zero)
                        {
                            await Task.Delay(delay, state.Token).ConfigureAwait(false);
                        }
                        continue;
                    }
                    logger.LogError(ex,
                        "outbox dispatch failed action={ActionId} kind={Kind} attempt={Attempt} retrying=false",
                        action.Id, action.Data.Kind, attempt);
                    action = MarkAction(context, action, ActionStatus.Failed, ex.Message, incrementAttempt: true);
                    var callback = state.OnDispatchError;
                    if (callback is not null)
                    {
                        try
                        {
                            callback(action, ex);
                        }
                        catch (Exception)
                        {
                            // Observability is best-effort and must never break the run.
                        }
                    }
                    throw;
                }
                logger.LogDebug("outbox dispatched action={ActionId} kind={Kind}",
                    action.Id, action.Data.Kind);
                MarkAction(context, action, ActionStatus.Dispatched, null, incrementAttempt: false);
                break;
            }
        }
    }

    private static Artifact<PendingAction> MarkAction(
        Context context,
        Artifact<PendingAction> action,
        ActionStatus status,
        string? error,
        bool incrementAttempt)
    {
        var updated = action.Data with
        {
            Status = status,
            Error = error,
            Attempts = action.Data.Attempts + (incrementAttempt ? 1 : 0),
        };
        var patch = new Patch { Author = "outbox" };
        patch.Operations.Add(new UpdateOperation(action.Id, updated, action.Version));
        context.ApplyPatch(patch);
        return context.Require<PendingAction>(action.Id);
    }

    private static string ReturnId(ArtifactEvent? trigger, RuntimeResources resources, object data)
    {
        if (trigger is not null)
        {
            var prefix = ArtifactTypes.PrefixOf(data.GetType());
            return $"{prefix}:{trigger.ArtifactId}:{Hashing.ShortHash(data)}";
        }
        return resources.IdFactory?.Invoke(ArtifactTypes.PrefixOf(data.GetType())) ?? AutoIds.For(data);
    }

    // --------------------------------------------------------------- HITL

    private static void BridgeResolvedQuestions(Context context)
    {
        foreach (var questionArtifact in context.List<PendingQuestion>())
        {
            var question = questionArtifact.Data;
            if (question.Status != QuestionStatus.Resolved || question.Resolution is null)
            {
                continue;
            }
            if (!ArtifactTypes.TryResolve(question.AnswerTypeId, out var answerType) || answerType is null)
            {
                throw new InvalidOperationException(
                    $"pending question '{questionArtifact.Id}': unknown answer type '{question.AnswerTypeId}'. " +
                    "Register the answer type with ArtifactTypes.Register<T>().");
            }
            var answerId = $"{ArtifactTypes.PrefixOf(answerType)}:{questionArtifact.Id}";
            if (context.Get(answerId) is not null)
            {
                continue;
            }
            var resolution = question.Resolution;
            if (!answerType.IsInstanceOfType(resolution))
            {
                if (resolution is JsonElement element)
                {
                    resolution = JsonSerializer.Deserialize(element.GetRawText(), answerType,
                        JsonDefaults.Options);
                }
                if (resolution is null || !answerType.IsInstanceOfType(resolution))
                {
                    throw new InvalidOperationException(
                        $"pending question '{questionArtifact.Id}': answer is not a {answerType.Name}");
                }
            }
            var patch = new Patch { Author = "human" };
            patch.Reads.Add(questionArtifact.Id);
            patch.Operations.Add(new CreateOperation(answerId, resolution));
            patch.Operations.Add(new LinkOperation(answerId, Relations.DerivedFrom, questionArtifact.Id));
            patch.Operations.Add(new UpdateOperation(questionArtifact.Id,
                question with { Status = QuestionStatus.Answered }, questionArtifact.Version));
            context.ApplyPatch(patch);
        }
    }
}
