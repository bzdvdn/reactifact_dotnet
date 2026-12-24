namespace Reactifact;

/// <summary>Mounts plan → execute → finish wiring on typed flows.</summary>
public static class PlanExecuteRecipes
{
    /// <summary>
    /// Mounts plan → execute → finish on <paramref name="flow"/> and returns
    /// the final answer port. Steps are created in one generation as
    /// <c>step:{goalId}:{index}</c>, each result runs in its own generation as
    /// <c>result:{stepId}</c>, and the final artifact is
    /// <c>final:{goalId}</c> linked <c>supported_by</c> to every result.
    /// </summary>
    public static Port<TFinal> AddPlanExecute<TGoal, TStep, TResult, TFinal>(
        this Flow flow,
        PlanExecute<TGoal, TStep, TResult, TFinal> runner,
        Port<TGoal> source,
        string name = "plan-execute")
        where TGoal : notnull
        where TStep : notnull, IPlanStep
        where TResult : notnull, IPlanResult
        where TFinal : notnull, IPlanFinal
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var planner = flow.Node<TStep>(
            $"{name}:planner",
            async ctx =>
            {
                var goalArt = ctx.Get<TGoal>("goal_art");
                if (ctx.Context.List<TStep>().Any(step => step.Data.GoalId == goalArt.Id))
                {
                    return NodeOutput<TStep>.None;
                }
                var steps = await runner.PlanAsync(ctx, goalArt, ctx.CancellationToken).ConfigureAwait(false);
                for (var index = 0; index < steps.Count; index++)
                {
                    var step = steps[index];
                    var id = $"step:{goalArt.Id}:{index}";
                    ctx.Changes.Create(step, id);
                    ctx.Changes.Link(id, "from_goal", goalArt.Id);
                }
                return NodeOutput<TStep>.None;
            },
            Inputs.Of(("goal_art", source.Created())),
            provenance: null);

        var resultWatch = flow.Watch<TResult>().Optional().Debounce();
        var executor = flow.Node<TResult>(
            $"{name}:executor",
            async ctx =>
            {
                var goals = ctx.Context.List<TGoal>();
                foreach (var goal in goals)
                {
                    var steps = StepsFor<TStep>(ctx.Context, goal.Id);
                    foreach (var step in steps)
                    {
                        var resultId = $"result:{step.Id}";
                        if (ctx.Context.Get(resultId) is not null)
                        {
                            continue;
                        }
                        var history = new List<Artifact<TResult>>();
                        foreach (var prior in steps)
                        {
                            if (prior.Id == step.Id)
                            {
                                break;
                            }
                            if (ctx.Context.Get<TResult>($"result:{prior.Id}") is { } existing)
                            {
                                history.Add(existing);
                            }
                        }
                        var data = await runner.ExecuteStepAsync(ctx, step, history, ctx.CancellationToken)
                            .ConfigureAwait(false);
                        ctx.Changes.Create(data, resultId);
                        ctx.Changes.Link(resultId, "executes", step.Id);
                        return NodeOutput<TResult>.None;
                    }
                }
                return NodeOutput<TResult>.None;
            },
            Inputs.Of(("step_art", planner.Created.Debounce()), ("result_art", resultWatch)),
            provenance: null);

        var finisher = flow.Node<TFinal>(
            $"{name}:finisher",
            async ctx =>
            {
                foreach (var goal in ctx.Context.List<TGoal>())
                {
                    var finalId = $"final:{goal.Id}";
                    if (ctx.Context.Get(finalId) is not null)
                    {
                        continue;
                    }
                    var steps = StepsFor<TStep>(ctx.Context, goal.Id);
                    if (steps.Count == 0)
                    {
                        continue;
                    }
                    var results = new List<Artifact<TResult>>();
                    var complete = true;
                    foreach (var step in steps)
                    {
                        var result = ctx.Context.Get<TResult>($"result:{step.Id}");
                        if (result is null)
                        {
                            complete = false;
                            break;
                        }
                        results.Add(result);
                    }
                    if (!complete)
                    {
                        continue;
                    }
                    var final = await runner.FinishAsync(ctx, goal, results, ctx.CancellationToken)
                        .ConfigureAwait(false);
                    ctx.Changes.Create(final, finalId);
                    foreach (var result in results)
                    {
                        ctx.Changes.Link(finalId, "supported_by", result.Id);
                    }
                }
                return NodeOutput<TFinal>.None;
            },
            Inputs.Of(("result_art", executor.Created.Debounce())),
            provenance: null);

        var finalPort = finisher.Created;
        flow.Output(finalPort);
        return finalPort;
    }

    /// <summary>Mounts the recipe from a node handle's created port.</summary>
    public static Port<TFinal> AddPlanExecute<TGoal, TStep, TResult, TFinal>(
        this Flow flow,
        PlanExecute<TGoal, TStep, TResult, TFinal> runner,
        NodeHandle<TGoal> source,
        string name = "plan-execute")
        where TGoal : notnull
        where TStep : notnull, IPlanStep
        where TResult : notnull, IPlanResult
        where TFinal : notnull, IPlanFinal
    {
        ArgumentNullException.ThrowIfNull(source);
        return flow.AddPlanExecute(runner, source.Created, name);
    }

    private static List<Artifact<TStep>> StepsFor<TStep>(IReadOnlyContext context, string goalId)
        where TStep : IPlanStep =>
        context.List<TStep>()
            .Where(step => string.Equals(step.Data.GoalId, goalId, StringComparison.Ordinal))
            .OrderBy(step => step.Data.Index)
            .ToList();
}
