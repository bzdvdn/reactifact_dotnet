using System.Text.Json;

namespace Reactifact;

/// <summary>
/// Reactive map-reduce recipe: stable <see cref="MapTask"/> artifacts fan out
/// through a map node, then a debounced reducer runs once all results exist.
/// </summary>
public static class MapReduce
{
    /// <summary>
    /// Runs <paramref name="map"/> over <paramref name="items"/> in an isolated
    /// child context, then reduces successful payloads in index order.
    /// </summary>
    /// <param name="parent">Parent context whose resources are reused.</param>
    /// <param name="items">Items to fan out.</param>
    /// <param name="map">Mapper receiving the task and cancellation token.</param>
    /// <param name="reduce">Reducer receiving successful payloads in index order.</param>
    /// <param name="key">Plan namespace key (default <c>map</c>).</param>
    /// <param name="keyFn">Optional stable item key factory (default index).</param>
    /// <param name="concurrency">Maximum concurrent map work (default 1).</param>
    /// <param name="onError">Failure policy (default fail fast).</param>
    /// <param name="inheritTrace">Collect a trace for the child run.</param>
    /// <param name="inheritBudget">Reuse the parent resources' active budget.</param>
    /// <param name="maxIterations">Generation limit for the child run.</param>
    /// <param name="name">Flow name prefix.</param>
    /// <param name="resources">Optional explicit resources overriding parent resources.</param>
    /// <param name="timeProvider">Optional clock for the child context.</param>
    /// <param name="cancellationToken">Cancellation for the run.</param>
    public static async Task<MapReduceResult> RunAsync(
        Context parent,
        IReadOnlyList<object?> items,
        Func<MapTask, CancellationToken, ValueTask<object?>> map,
        Func<IReadOnlyList<IReadOnlyDictionary<string, object?>>, CancellationToken, ValueTask<object?>> reduce,
        string key = "map",
        Func<object?, int, string>? keyFn = null,
        int? concurrency = null,
        MapReduceOnError onError = MapReduceOnError.FailFast,
        bool inheritTrace = true,
        bool inheritBudget = true,
        int maxIterations = 100,
        string name = "map-reduce",
        RuntimeResources? resources = null,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(reduce);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (maxIterations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxIterations), "maxIterations must be >= 1");
        }
        if (concurrency is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(concurrency), "concurrency must be >= 1");
        }
        var effectiveResources = resources ?? parent.Resources ?? new RuntimeResources();
        var child = new Context(timeProvider ?? TimeProvider.System, effectiveResources);
        var taskIds = new List<string>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var itemKey = keyFn is not null ? keyFn(items[index], index) : index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var taskId = $"map-task:{key}:{index}:{itemKey}";
            child.Create(new MapTask(key, index, PayloadOf(items[index])), taskId);
            taskIds.Add(taskId);
        }
        var planId = $"map-plan:{key}";
        var plan = child.Create(new MapPlan(key, items.Count, taskIds), planId);
        if (items.Count == 0)
        {
            var reduced = child.Create(
                new MapReduced(key, PayloadOf(await reduce([], cancellationToken).ConfigureAwait(false))),
                $"map-reduced:{key}");
            return new MapReduceResult
            {
                Context = child,
                Plan = plan,
                Reduced = reduced,
                ParentRunId = ParentRunIdOf(effectiveResources),
            };
        }

        var flow = new Flow(name);
        var taskPort = flow.Input<MapTask>();
        var worker = flow.Node<MapResult>(
            $"{name}-map",
            async ctx =>
            {
                var task = ctx.Get<MapTask>("task").Data;
                try
                {
                    var value = await map(task, ctx.CancellationToken).ConfigureAwait(false);
                    return NodeOutput.Create(
                        new MapResult(task.Key, task.Index, PayloadOf(value)),
                        $"map-result:{task.Key}:{task.Index}");
                }
                catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (onError == MapReduceOnError.Collect)
                {
                    return NodeOutput.Create(
                        new MapResult(task.Key, task.Index, new Dictionary<string, object?>(), $"{ex.GetType().Name}: {ex.Message}"),
                        $"map-result:{task.Key}:{task.Index}");
                }
            },
            Inputs.Of(("task", taskPort)),
            provenance: null);
        var reducer = flow.Node<MapReduced>(
            $"{name}-reduce",
            async ctx =>
            {
                var planArt = ctx.Context.Get<MapPlan>(planId);
                if (planArt is null || ctx.Context.Get($"map-reduced:{key}") is not null)
                {
                    return NodeOutput<MapReduced>.None;
                }
                var matched = ctx.Context.List<MapResult>()
                    .Where(result => string.Equals(result.Data.Key, key, StringComparison.Ordinal))
                    .OrderBy(result => result.Data.Index)
                    .ToArray();
                if (matched.Length < planArt.Data.Total)
                {
                    return NodeOutput<MapReduced>.None;
                }
                var successful = matched
                    .Where(result => result.Data.Error is null)
                    .Select(result => result.Data.Payload)
                    .ToArray();
                var value = await reduce(successful, ctx.CancellationToken).ConfigureAwait(false);
                return NodeOutput.Create(
                    new MapReduced(key, PayloadOf(value), matched.Length - successful.Length),
                    $"map-reduced:{key}");
            },
            Inputs.Of(("results", worker.Created.Debounce())),
            provenance: null);
        flow.Output(reducer);

        var budget = inheritBudget && effectiveResources.Budget is { } inherited ? inherited : new Budget();
        var run = await flow.BuildApplication(new RunConfig
        {
            Resources = effectiveResources,
            Traces = inheritTrace,
            Budget = budget,
            MaxConcurrency = concurrency ?? 1,
            MaxIterations = maxIterations,
        }).RunAsync(child, budget: budget, cancellationToken: cancellationToken).ConfigureAwait(false);
        var results = child.List<MapResult>().OrderBy(result => result.Data.Index).ToArray();
        return new MapReduceResult
        {
            Context = child,
            Plan = plan,
            Results = results,
            Failures = results.Where(result => result.Data.Error is not null).ToArray(),
            Reduced = child.Get<MapReduced>($"map-reduced:{key}"),
            Run = run,
            ParentRunId = ParentRunIdOf(effectiveResources),
        };
    }

    private static IReadOnlyDictionary<string, object?> PayloadOf(object? value)
    {
        if (value is null)
        {
            return new Dictionary<string, object?>();
        }
        if (value is IReadOnlyDictionary<string, object?> dictionary)
        {
            return new Dictionary<string, object?>(dictionary);
        }
        if (value is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            return element.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal);
        }
        if (value is string or int or long or double or decimal or bool or float or short or byte)
        {
            return new Dictionary<string, object?> { ["value"] = value };
        }
        var serialized = JsonSerializer.SerializeToElement(value, JsonDefaults.Options);
        if (serialized.ValueKind == JsonValueKind.Object)
        {
            return serialized.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal);
        }
        return new Dictionary<string, object?> { ["value"] = serialized.Clone() };
    }

    private static string ParentRunIdOf(RuntimeResources resources) =>
        resources.Get("run_id") as string ?? "";
}
