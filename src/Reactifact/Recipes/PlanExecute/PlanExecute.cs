namespace Reactifact;

/// <summary>
/// Domain hooks for the plan → execute-one-step-per-generation → finish recipe.
/// The recipe owns artifact ids, ordering, idempotent re-entry and completion;
/// <c>PlanExecuteRecipes.AddPlanExecute</c>
/// mounts it on a flow.
/// </summary>
/// <typeparam name="TGoal">Goal artifact payload type.</typeparam>
/// <typeparam name="TStep">Plan step payload type.</typeparam>
/// <typeparam name="TResult">Per-step result payload type.</typeparam>
/// <typeparam name="TFinal">Final answer payload type.</typeparam>
public abstract class PlanExecute<TGoal, TStep, TResult, TFinal>
    where TGoal : notnull
    where TStep : notnull, IPlanStep
    where TResult : notnull, IPlanResult
    where TFinal : notnull, IPlanFinal
{
    /// <summary>Produces the ordered steps for a goal (called once per goal).</summary>
    public abstract ValueTask<IReadOnlyList<TStep>> PlanAsync(
        NodeContext context,
        Artifact<TGoal> goal,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one step. <paramref name="history"/> holds prior steps' results
    /// for the same goal in index order.
    /// </summary>
    public abstract ValueTask<TResult> ExecuteStepAsync(
        NodeContext context,
        Artifact<TStep> step,
        IReadOnlyList<Artifact<TResult>> history,
        CancellationToken cancellationToken = default);

    /// <summary>Combines every step result for a goal into the final artifact.</summary>
    public abstract ValueTask<TFinal> FinishAsync(
        NodeContext context,
        Artifact<TGoal>? goal,
        IReadOnlyList<Artifact<TResult>> results,
        CancellationToken cancellationToken = default);

    /// <summary>Builds a runner from delegates.</summary>
    public static PlanExecute<TGoal, TStep, TResult, TFinal> FromFuncs(
        Func<NodeContext, Artifact<TGoal>, CancellationToken, ValueTask<IReadOnlyList<TStep>>> plan,
        Func<NodeContext, Artifact<TStep>, IReadOnlyList<Artifact<TResult>>, CancellationToken, ValueTask<TResult>> executeStep,
        Func<NodeContext, Artifact<TGoal>?, IReadOnlyList<Artifact<TResult>>, CancellationToken, ValueTask<TFinal>> finish)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(executeStep);
        ArgumentNullException.ThrowIfNull(finish);
        return new DelegatePlanExecute(plan, executeStep, finish);
    }

    private sealed class DelegatePlanExecute(
        Func<NodeContext, Artifact<TGoal>, CancellationToken, ValueTask<IReadOnlyList<TStep>>> plan,
        Func<NodeContext, Artifact<TStep>, IReadOnlyList<Artifact<TResult>>, CancellationToken, ValueTask<TResult>> executeStep,
        Func<NodeContext, Artifact<TGoal>?, IReadOnlyList<Artifact<TResult>>, CancellationToken, ValueTask<TFinal>> finish)
        : PlanExecute<TGoal, TStep, TResult, TFinal>
    {
        public override ValueTask<IReadOnlyList<TStep>> PlanAsync(
            NodeContext context,
            Artifact<TGoal> goal,
            CancellationToken cancellationToken = default) => plan(context, goal, cancellationToken);

        public override ValueTask<TResult> ExecuteStepAsync(
            NodeContext context,
            Artifact<TStep> step,
            IReadOnlyList<Artifact<TResult>> history,
            CancellationToken cancellationToken = default) => executeStep(context, step, history, cancellationToken);

        public override ValueTask<TFinal> FinishAsync(
            NodeContext context,
            Artifact<TGoal>? goal,
            IReadOnlyList<Artifact<TResult>> results,
            CancellationToken cancellationToken = default) => finish(context, goal, results, cancellationToken);
    }
}
