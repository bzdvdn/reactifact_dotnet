using Microsoft.Extensions.Logging;
using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Reactifact;

internal sealed partial class Runtime
{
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
            Timestamp = state.Context.TimeProvider.GetUtcNow(),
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
                Reads = ToReads(execution.Item.Inputs, execution.Context?.ImplicitReads, context),
                Operations = state.Trace?.TakeOperations(node.Name, state.Iterations) ?? [],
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
                Timestamp = state.Context.TimeProvider.GetUtcNow(),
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
                Timestamp = state.Context.TimeProvider.GetUtcNow(),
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

    private static IReadOnlyList<ArtifactRef> ToReads(
        ResolvedInputs inputs,
        IReadOnlyList<IArtifact>? implicitReads,
        Context context)
    {
        _ = context;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var refs = new List<ArtifactRef>();
        foreach (var artifact in inputs.Map.Values.SelectMany(list => list))
        {
            if (seen.Add(artifact.Id))
            {
                refs.Add(ToRef(artifact, "read"));
            }
        }
        if (implicitReads is not null)
        {
            foreach (var artifact in implicitReads)
            {
                if (seen.Add(artifact.Id))
                {
                    refs.Add(ToRef(artifact, "read"));
                }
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
        var writer = new PreviewBufferWriter(maxChars * 4 + 1024);
        var truncated = false;
        try
        {
            using var jsonWriter = new Utf8JsonWriter(writer, new JsonWriterOptions
            {
                Encoder = JsonDefaults.Options.Encoder,
            });
            JsonSerializer.Serialize(jsonWriter, artifact.Data, artifact.DataType, JsonDefaults.Options);
            jsonWriter.Flush();
        }
        catch (PreviewLimitExceededException)
        {
            truncated = true;
        }
        catch (Exception)
        {
            return "";
        }
        var json = Encoding.UTF8.GetString(writer.WrittenSpan).TrimEnd('\uFFFD');
        if (json.Length > maxChars)
        {
            json = json[..maxChars];
            truncated = true;
        }
        return truncated ? json + "…" : json;
    }

    private sealed class PreviewLimitExceededException : Exception;

    private sealed class PreviewBufferWriter(int limit) : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[Math.Min(limit, 1024)];
        private int _written;

        public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

        public void Advance(int count)
        {
            if (count < 0 || _written + count > _buffer.Length)
            {
                throw new PreviewLimitExceededException();
            }
            _written += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _buffer.AsMemory(_written);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Ensure(sizeHint);
            return _buffer.AsSpan(_written);
        }

        private void Ensure(int sizeHint)
        {
            if (sizeHint <= 0)
            {
                sizeHint = 1;
            }
            if (_buffer.Length - _written >= sizeHint)
            {
                return;
            }
            var needed = Math.Max(_written + sizeHint, _buffer.Length * 2);
            if (needed > limit)
            {
                needed = limit;
            }
            if (needed - _written < sizeHint)
            {
                throw new PreviewLimitExceededException();
            }
            Array.Resize(ref _buffer, needed);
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
            .Where(binding => binding.Value.IsTrigger)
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
        var startedAt = state.Context.TimeProvider.GetUtcNow();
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
            Timestamp = state.Context.TimeProvider.GetUtcNow(),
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

}
