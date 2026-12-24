using Reactifact;

namespace Reactifact.Tests;

public class V048RecipeTests
{
    private sealed record Goal(string Text);
    private sealed record Step(string GoalId = "", int Index = 0, string Instruction = "") : IPlanStep;
    private sealed record StepResult(string GoalId = "", int Index = 0, string Output = "") : IPlanResult;
    private sealed record FinalAnswer(string GoalId = "", string Text = "") : IPlanFinal;

    private sealed class DemoPlanExecute : PlanExecute<Goal, Step, StepResult, FinalAnswer>
    {
        public override ValueTask<IReadOnlyList<Step>> PlanAsync(
            NodeContext context,
            Artifact<Goal> goal,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<Step>>(
            [
                new Step(goal.Id, 0, $"step for: {goal.Data.Text}"),
                new Step(goal.Id, 1, "second step"),
            ]);

        public override ValueTask<StepResult> ExecuteStepAsync(
            NodeContext context,
            Artifact<Step> step,
            IReadOnlyList<Artifact<StepResult>> history,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal(step.Data.Index, history.Count);
            return ValueTask.FromResult(new StepResult(step.Data.GoalId, step.Data.Index, $"did: {step.Data.Instruction}"));
        }

        public override ValueTask<FinalAnswer> FinishAsync(
            NodeContext context,
            Artifact<Goal>? goal,
            IReadOnlyList<Artifact<StepResult>> results,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new FinalAnswer(
                goal?.Id ?? "",
                $"{goal?.Data.Text ?? "?"}: {string.Join(" | ", results.Select(result => result.Data.Output))}"));
    }

    [Fact]
    public async Task PlanExecute_Runs_Sequentially_Is_Idempotent_And_Handles_Concurrent_Goals()
    {
        var flow = new Flow("plan-execute");
        var goal = flow.Input<Goal>();
        flow.AddPlanExecute(new DemoPlanExecute(), goal);
        var app = flow.BuildApplication();

        var result = await app.RunAsync(new Goal("build a shed"));
        var goalArtifact = Assert.Single(result.Context.List<Goal>());
        var steps = result.Context.List<Step>().OrderBy(step => step.Data.Index).ToArray();
        Assert.Equal([0, 1], steps.Select(step => step.Data.Index).ToArray());
        Assert.All(steps, step => Assert.Equal(goalArtifact.Id, step.Data.GoalId));
        Assert.Equal([$"step:{goalArtifact.Id}:0", $"step:{goalArtifact.Id}:1"], steps.Select(step => step.Id).ToArray());
        var results = result.Context.List<StepResult>();
        Assert.Equal(2, results.Count);
        var final = Assert.Single(result.Context.List<FinalAnswer>());
        Assert.Equal("build a shed: did: step for: build a shed | did: second step", final.Data.Text);
        Assert.Equal(goalArtifact.Id, final.Data.GoalId);
        Assert.Equal(
            results.Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            result.Context.Related(final.Id, "supported_by").Select(item => item.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        var rerun = await app.RunAsync(result.Context);
        Assert.Single(rerun.Context.List<FinalAnswer>());
        Assert.Equal(2, rerun.Context.List<Step>().Count);

        var context = new Context();
        context.Create(new Goal("A"));
        context.Create(new Goal("B"));
        var concurrent = await app.RunAsync(context);
        var finals = concurrent.Context.List<FinalAnswer>();
        Assert.Equal(2, finals.Count);
        var goals = concurrent.Context.List<Goal>();
        Assert.Contains(finals, item => item.Data.GoalId == goals[0].Id && item.Data.Text.StartsWith("A:", StringComparison.Ordinal));
        Assert.Contains(finals, item => item.Data.GoalId == goals[1].Id && item.Data.Text.StartsWith("B:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlanExecute_FromFuncs_Builds_Pipeline_Without_Subclassing()
    {
        var runner = PlanExecute<Goal, Step, StepResult, FinalAnswer>.FromFuncs(
            (_, goal, _) => ValueTask.FromResult<IReadOnlyList<Step>>(
            [
                new Step(goal.Id, 0, "a"),
                new Step(goal.Id, 1, "b"),
            ]),
            (_, step, history, _) =>
            {
                Assert.Equal(step.Data.Index, history.Count);
                return ValueTask.FromResult(new StepResult(step.Data.GoalId, step.Data.Index, "done:" + step.Data.Instruction));
            },
            (_, goal, results, _) => ValueTask.FromResult(new FinalAnswer(
                goal?.Id ?? "",
                string.Join(",", results.Select(result => result.Data.Output)))));
        var flow = new Flow("from-funcs");
        var goal = flow.Input<Goal>();
        flow.AddPlanExecute(runner, goal);
        var names = flow.Wiring().Nodes.Select(node => node.Name).Take(3).ToArray();
        Assert.Equal(["plan-execute:planner", "plan-execute:executor", "plan-execute:finisher"], names);
        var result = await flow.BuildApplication().RunAsync(new Goal("x"));
        Assert.Equal("done:a,done:b", result.Require<FinalAnswer>().Data.Text);
    }

    private sealed record Topic(string Text);

    private sealed record Draft(
        string TopicId = "",
        int Round = 0,
        string Status = "draft",
        string Text = "") : IReflectionDraft;

    private sealed record Review(
        string TopicId = "",
        int Round = 0,
        double Score = 0,
        string Feedback = "") : IReflectionReview;

    private sealed record ReflectionFinal(
        string TopicId = "",
        string Text = "",
        int Rounds = 0) : IReflectionFinal;

    private sealed class DemoReflection : ReflectionLoop<Topic, Draft, Review, ReflectionFinal>
    {
        public override ValueTask<Draft> DraftAsync(
            NodeContext context,
            Artifact<Topic> topic,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Draft(topic.Id, 0, DraftStatus, $"v0: {topic.Data.Text}"));

        public override ValueTask<(double Score, string Feedback)> CritiqueAsync(
            NodeContext context,
            Artifact<Draft> draft,
            CancellationToken cancellationToken = default)
        {
            var score = draft.Data.Text.Contains("always low", StringComparison.Ordinal)
                ? 0.1
                : draft.Data.Round == 0 ? 0.4 : 0.9;
            return ValueTask.FromResult((score, $"feedback for round {draft.Data.Round}"));
        }

        public override ValueTask<Draft> RewriteAsync(
            NodeContext context,
            Artifact<Draft> draft,
            string feedback,
            int nextRound,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new Draft(
                draft.Data.TopicId,
                nextRound,
                DraftStatus,
                $"{draft.Data.Text} + fix({feedback})"));

        public override ValueTask<ReflectionFinal> FinishAsync(
            NodeContext context,
            Artifact<Draft> draft,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ReflectionFinal(
                draft.Data.TopicId,
                draft.Data.Text,
                draft.Data.Round));

        public override Review CreateReview(string topicId, int round, double score, string feedback) =>
            new(topicId, round, score, feedback);

        public override Draft MarkAccepted(Draft draft) => draft with { Status = AcceptedStatus };
    }

    [Fact]
    public async Task Reflection_Accepts_Rewrites_Stops_At_MaxRounds_And_Handles_Concurrent_Topics()
    {
        var flow = new Flow("reflection");
        var topic = flow.Input<Topic>();
        flow.AddReflectionLoop(new DemoReflection(), topic);
        var app = flow.BuildApplication();

        var accepted = await app.RunAsync(new Topic("hydropower"));
        var draft = Assert.Single(accepted.Context.List<Draft>());
        Assert.Equal("accepted", draft.Data.Status);
        Assert.Equal(1, draft.Data.Round);
        var reviews = accepted.Context.List<Review>().OrderBy(review => review.Data.Round).ToArray();
        Assert.Equal([0, 1], reviews.Select(review => review.Data.Round).ToArray());
        var final = Assert.Single(accepted.Context.List<ReflectionFinal>());
        Assert.Equal(1, final.Data.Rounds);
        Assert.Equal("v0: hydropower + fix(feedback for round 0)", final.Data.Text);
        Assert.Equal([draft.Id], accepted.Context.Related(final.Id, "based_on").Select(item => item.Id).ToArray());

        var capped = await app.RunAsync(new Topic("always low quality topic"));
        var cappedDraft = Assert.Single(capped.Context.List<Draft>());
        Assert.Equal("draft", cappedDraft.Data.Status);
        Assert.Equal(2, cappedDraft.Data.Round);
        Assert.Equal([0, 1, 2], capped.Context.List<Review>().OrderBy(review => review.Data.Round).Select(review => review.Data.Round).ToArray());
        Assert.Equal(2, Assert.Single(capped.Context.List<ReflectionFinal>()).Data.Rounds);

        var context = new Context();
        context.Create(new Topic("alpha"));
        context.Create(new Topic("beta"));
        var concurrent = await app.RunAsync(context);
        Assert.Equal(2, concurrent.Context.List<ReflectionFinal>().Count);
        Assert.Contains(concurrent.Context.List<ReflectionFinal>(), item => item.Data.TopicId == context.List<Topic>()[0].Id);
        var alphaId = context.List<Topic>()[0].Id;
        Assert.Single(concurrent.Context.List<Draft>(), item => item.Data.TopicId == alphaId && item.Data.Status == "accepted");
    }

    [Fact]
    public async Task Reflection_FromFuncs_Builds_Pipeline_Without_Subclassing()
    {
        var loop = ReflectionLoop<Topic, Draft, Review, ReflectionFinal>.FromFuncs(
            (_, topic, _) => ValueTask.FromResult(new Draft(topic.Id, 0, "draft", $"v0: {topic.Data.Text}")),
            (_, draft, _) => ValueTask.FromResult((draft.Data.Round == 0 ? 0.4 : 0.9, $"feedback for round {draft.Data.Round}")),
            (_, draft, feedback, nextRound, _) => ValueTask.FromResult(new Draft(
                draft.Data.TopicId, nextRound, "draft", $"{draft.Data.Text} + fix({feedback})")),
            (_, draft, _) => ValueTask.FromResult(new ReflectionFinal(draft.Data.TopicId, draft.Data.Text, draft.Data.Round)),
            (topicId, round, score, feedback) => new Review(topicId, round, score, feedback),
            draft => draft with { Status = "accepted" });
        var flow = new Flow("reflection");
        var topic = flow.Input<Topic>();
        flow.AddReflectionLoop(loop, topic);
        Assert.Equal(
            ["reflection:draft", "reflection:critic", "reflection:rewrite", "reflection:finalize"],
            flow.Wiring().Nodes.Select(node => node.Name).Take(4).ToArray());
        var result = await flow.BuildApplication().RunAsync(new Topic("heal"));
        var final = Assert.Single(result.Context.List<ReflectionFinal>());
        Assert.Equal(1, final.Data.Rounds);
        Assert.StartsWith("v0: heal + fix(", final.Data.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MapReduce_Fans_Out_Reduces_Collects_Failures_And_Handles_Empty_Input()
    {
        var result = await MapReduce.RunAsync(
            new Context(),
            ["a", "b", "c"],
            (task, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?>
            {
                ["text"] = ((string)task.Payload["value"]!).ToUpperInvariant(),
            }),
            (rows, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?>
            {
                ["joined"] = string.Join(",", rows.Select(row => row["text"])),
            }),
            key: "upper",
            concurrency: 3);
        Assert.Equal([0, 1, 2], result.Results.Select(item => item.Data.Index).ToArray());
        Assert.All(result.Results, item => Assert.Null(item.Data.Error));
        Assert.Empty(result.Failures);
        Assert.Equal("A,B,C", result.Reduced!.Data.Payload["joined"]);
        Assert.Equal(0, result.Reduced.Data.Failures);
        Assert.Equal("map-reduced:upper", result.Reduced.Id);
        Assert.Equal("map-plan:upper", result.Plan.Id);

        var collected = await MapReduce.RunAsync(
            new Context(),
            ["ok", "bad", "fine"],
            (task, _) =>
            {
                var value = (string)task.Payload["value"]!;
                if (value == "bad")
                {
                    throw new InvalidOperationException("boom");
                }
                return ValueTask.FromResult<object?>(new Dictionary<string, object?> { ["text"] = value });
            },
            (rows, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?>
            {
                ["joined"] = string.Join(",", rows.Select(row => row["text"])),
            }),
            key: "collect",
            onError: MapReduceOnError.Collect);
        var failure = Assert.Single(collected.Failures);
        Assert.Equal(1, failure.Data.Index);
        Assert.Contains("InvalidOperationException", failure.Data.Error);
        Assert.Equal("ok,fine", collected.Reduced!.Data.Payload["joined"]);
        Assert.Equal(1, collected.Reduced.Data.Failures);

        var fastError = await Assert.ThrowsAsync<NodeExecutionException>(() => MapReduce.RunAsync(
            new Context(),
            [1],
            (_, _) => throw new InvalidOperationException("stop"),
            (_, _) => ValueTask.FromResult<object?>(0),
            key: "fail",
            onError: MapReduceOnError.FailFast));
        Assert.Contains("stop", fastError.ToString());

        var stable = await MapReduce.RunAsync(
            new Context(),
            [new Dictionary<string, object?> { ["id"] = "x" }, new Dictionary<string, object?> { ["id"] = "y" }],
            (task, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?> { ["id"] = task.Payload["id"] }),
            (rows, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?> { ["count"] = rows.Count }),
            key: "stable",
            keyFn: (item, _) => ((IReadOnlyDictionary<string, object?>)item!)["id"]!.ToString()!);
        Assert.Equal(["map-task:stable:0:x", "map-task:stable:1:y"], stable.Plan.Data.TaskIds.ToArray());
        Assert.Equal(2, stable.Reduced!.Data.Payload["count"]);

        var empty = await MapReduce.RunAsync(
            new Context(),
            [],
            (_, _) => ValueTask.FromResult<object?>(null),
            (rows, _) => ValueTask.FromResult<object?>(new Dictionary<string, object?> { ["count"] = rows.Count }),
            key: "empty");
        Assert.Empty(empty.Results);
        Assert.Equal(0, empty.Reduced!.Data.Payload["count"]);
    }

    private sealed record Question(string Text);
    private sealed record Answer(string Text);
    private sealed record Note(string Text);

    private static Flow AgentFlow<TInput, TOutput>(
        string name,
        Func<TInput, TOutput> handler)
    {
        var flow = new Flow(name);
        var source = flow.Input<TInput>(name);
        var output = flow.Node<TOutput>(
            name,
            ctx => handler(ctx.Get<TInput>(name).Data),
            Inputs.Of((name, source)),
            provenance: null);
        flow.Output(output);
        return flow;
    }

    [Fact]
    public async Task Swarm_Hands_Off_Records_Provenance_And_Guards_Cycles_Limits_And_Outputs()
    {
        var triage = AgentFlow<Question, Handoff>("triage", question =>
            new Handoff
            {
                To = "billing",
                Reason = "refund",
                Payload = new Dictionary<string, object?> { ["text"] = question.Text },
            });
        var billing = AgentFlow<Handoff, Answer>("billing", handoff =>
            new Answer($"billing: {handoff.Payload["text"]}"));
        var result = await Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow> { ["triage"] = triage, ["billing"] = billing },
            start: "triage",
            input: new Question("refund"),
            finalType: typeof(Answer),
            maxHops: 4);
        Assert.Equal("billing: refund", Assert.IsType<Answer>(result.Final!.Data).Text);
        var handoff = Assert.Single(result.Handoffs);
        Assert.Equal("triage", handoff.Data.FromAgent);
        Assert.Equal("billing", handoff.Data.To);
        Assert.Equal(1, handoff.Data.Hop);
        Assert.Equal(2, result.RunIds.Count);
        Assert.All(result.RunIds, id => Assert.StartsWith("run:", id, StringComparison.Ordinal));
        Assert.Equal(2, result.Context.Relations().Count);

        var loopA = AgentFlow<Handoff, Handoff>("a", _ => new Handoff { To = "b", Reason = "again" });
        var loopB = AgentFlow<Handoff, Handoff>("b", _ => new Handoff { To = "a", Reason = "back" });
        var agents = new Dictionary<string, Flow> { ["a"] = loopA, ["b"] = loopB };
        await Assert.ThrowsAsync<SwarmCycle>(() => Swarm.RunAsync(
            new Context(), agents, start: "a", input: new Handoff { To = "b" }, maxHops: 10));
        await Assert.ThrowsAsync<SwarmLimit>(() => Swarm.RunAsync(
            new Context(), agents, start: "a", input: new Handoff { To = "b" }, maxHops: 2, allowRepeat: true));

        var missingTarget = AgentFlow<Question, Handoff>("a", _ => new Handoff { To = "missing" });
        await Assert.ThrowsAsync<SwarmError>(() => Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow> { ["a"] = missingTarget },
            start: "a",
            input: new Question("x")));
        await Assert.ThrowsAsync<SwarmError>(() => Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow>(),
            start: "missing",
            input: new Question("x")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow> { ["a"] = missingTarget },
            start: "a",
            input: new Question("x"),
            maxHops: 0));

        var note = AgentFlow<Question, Note>("a", _ => new Note("not final"));
        var error = await Assert.ThrowsAsync<SwarmError>(() => Swarm.RunAsync(
            new Context(),
            new Dictionary<string, Flow> { ["a"] = note },
            start: "a",
            input: new Question("x"),
            finalType: typeof(Answer)));
        Assert.Contains("Answer", error.Message);
    }
}
