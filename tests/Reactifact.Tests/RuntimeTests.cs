using Reactifact;

namespace Reactifact.Tests;

public class RuntimeTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Extra(string Text);
    private sealed record Tally(int Value);
    private sealed record Counted(int Seen);
    private sealed record Table(string Locator, int Rows);
    private sealed record Loaded(string Text);
    private sealed record Sum(int Total);
    private sealed record Counter(int Value);
    private sealed record Slow(string Text);
    private sealed record Marker(string Name, int Order);
    private sealed record Left(string Text);
    private sealed record Observation(bool Saw);
    private sealed record Planned(string Text);
    private sealed record Question(string Text);
    private sealed record Delivery(string Text);
    private sealed record Start(string Text);
    private sealed record Step1(string Text);
    private sealed record Review(string Text);
    private sealed record Step2(string Text);
    private sealed record Done(string Text);

    [Fact]
    public async Task Updated_Port_Wakes_Only_On_Updates()
    {
        var flow = new Flow("updated");
        var tally = flow.Input<Tally>();
        var counted = flow.Node<Counted>("count",
            ctx => new Counted(ctx.Value<Tally>("tally").Value),
            new Dictionary<string, Port> { ["tally"] = tally.Updated() });
        flow.Output(counted);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Tally(0), "tally");
        var first = await app.RunAsync(context);
        Assert.Equal(0, first.Runs);
        Assert.Null(first.Latest<Counted>());

        context.Update("tally", new Tally(5));
        var second = await app.RunAsync(context);
        Assert.Equal(1, second.Runs);
        Assert.Equal(5, second.Require<Counted>().Data.Seen);
    }

    [Fact]
    public async Task Changed_Port_Wakes_On_Create_And_Update()
    {
        var flow = new Flow("changed");
        var tally = flow.Input<Tally>();
        var counted = flow.Node<Counted>("count",
            ctx => new Counted(ctx.Value<Tally>("tally").Value),
            new Dictionary<string, Port> { ["tally"] = tally.Changed() });
        flow.Output(counted);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Tally(0), "tally");
        var first = await app.RunAsync(context);
        Assert.Equal(1, first.Runs);
        Assert.Equal(0, first.Require<Counted>().Data.Seen);

        context.Update("tally", new Tally(7));
        var second = await app.RunAsync(context);
        Assert.Equal(1, second.Runs);
        Assert.Equal(7, second.Require<Counted>().Data.Seen);
        Assert.Equal(2, second.Context.List<Counted>().Count);
    }

    [Fact]
    public async Task Where_Predicate_Selects_Only_Matching_Artifacts()
    {
        var flow = new Flow("predicate");
        var tables = flow.Input<Table>();
        var loaded = flow.Node<Loaded>("load",
            ctx => new Loaded($"{ctx.Value<Table>("table").Locator}:{ctx.Value<Table>("table").Rows}"),
            new Dictionary<string, Port>
            {
                ["table"] = tables.Where(t => t.Locator == "budget.csv"),
            });
        flow.Output(loaded);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Table("transactions.csv", 6), "transactions");
        var first = await app.RunAsync(context);
        Assert.Equal(0, first.Runs);
        Assert.Null(first.Latest<Loaded>());

        context.Create(new Table("budget.csv", 2), "budget");
        var second = await app.RunAsync(context);
        Assert.Equal(1, second.Runs);
        Assert.Equal("budget.csv:2", second.Require<Loaded>().Data.Text);
    }

    [Fact]
    public async Task Many_Port_Delivers_All_Matching_Artifacts()
    {
        var flow = new Flow("many");
        var start = flow.Input<Seed>();
        var tables = flow.Input<Table>();
        var sum = flow.Node<Sum>("sum",
            ctx => NodeOutput.Create(new Sum(ctx.GetAll<Table>("tables").Sum(t => t.Data.Rows)), id: "sum:1"),
            new Dictionary<string, Port>
            {
                ["start"] = start,
                ["tables"] = tables.Many().Readonly(),
            });
        flow.Output(sum);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Table("a.csv", 2), "t1");
        context.Create(new Table("b.csv", 3), "t2");
        context.Create(new Seed("go"), "start");
        var result = await app.RunAsync(context);
        Assert.Equal(5, result.Require<Sum>().Data.Total);
    }

    [Fact]
    public async Task Lower_Priority_Runs_First_Regardless_Of_Registration_Order()
    {
        var order = new List<string>();
        var flow = new Flow("priority");
        var seed = flow.Input<Seed>();
        flow.Node<Answer>("late", ctx =>
        {
            order.Add("late");
            return new Answer("late");
        }, new Dictionary<string, Port> { ["seed"] = seed }, priority: 10);
        var early = flow.Node<Answer>("early", ctx =>
        {
            order.Add("early");
            return new Answer("early");
        }, new Dictionary<string, Port> { ["seed"] = seed }, priority: 0);
        flow.Output(early);

        var result = await flow.BuildApplication().RunAsync(new Seed("go"));

        Assert.Equal(["early", "late"], order);
        Assert.Equal(["early", "late"], result.Context.Commits.Select(c => c.Author).ToArray());
    }

    [Fact]
    public async Task Optional_Input_Does_Not_Gate_But_Required_Input_Does()
    {
        var start = new Seed("go");

        var optionalFlow = new Flow("optional");
        var optionalSeed = optionalFlow.Input<Seed>();
        var extra = optionalFlow.Input<Extra>();
        var optionalOut = optionalFlow.Node<Loaded>("optional", ctx =>
            new Loaded(ctx.TryGet<Extra>("extra") is null ? "none" : "some"),
            new Dictionary<string, Port>
            {
                ["seed"] = optionalSeed,
                ["extra"] = extra.Optional(),
            });
        optionalFlow.Output(optionalOut);
        var optionalResult = await optionalFlow.BuildApplication().RunAsync(start);
        Assert.Equal("none", optionalResult.Require<Loaded>().Data.Text);
        Assert.Equal(1, optionalResult.Runs);

        var requiredFlow = new Flow("required");
        var requiredSeed = requiredFlow.Input<Seed>();
        var requiredExtra = requiredFlow.Input<Extra>();
        var requiredOut = requiredFlow.Node<Loaded>("required", ctx =>
            new Loaded(ctx.Value<Extra>("extra").Text),
            new Dictionary<string, Port>
            {
                ["seed"] = requiredSeed,
                ["extra"] = requiredExtra,
            });
        requiredFlow.Output(requiredOut);
        var requiredResult = await requiredFlow.BuildApplication().RunAsync(new Seed("go"));
        Assert.Null(requiredResult.Latest<Loaded>());
        Assert.Equal(0, requiredResult.Runs);
    }

    [Fact]
    public async Task Noop_Node_Run_Is_Not_Committed_And_Emits_No_Event()
    {
        var flow = new Flow("noop");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("same",
            ctx => NodeOutput.Create(new Answer("constant"), id: "answer:const"),
            new Dictionary<string, Port> { ["seed"] = seed.Changed() });
        flow.Output(answer);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var first = await app.RunAsync(context);
        Assert.Equal(1, first.Runs);
        Assert.Equal(1, context.Version);
        Assert.Single(context.Commits);

        var before = context.Version;
        context.Touch("seed");
        var second = await app.RunAsync(context);
        Assert.Equal(1, second.Runs);
        Assert.Equal(before, context.Version);
        Assert.Single(context.Commits);
        Assert.Empty(context.PendingEvents);
    }

    [Fact]
    public async Task MaxRuns_Budget_Stops_A_Cycle()
    {
        var flow = new Flow("cycle");
        var counter = flow.Input<Counter>();
        var loop = flow.Node<Counter>("loop",
            ctx => NodeOutput.Updated<Counter>("counter",
                new Counter(ctx.Value<Counter>("counter").Value + 1)),
            new Dictionary<string, Port> { ["counter"] = counter.Changed() });
        flow.Output(loop);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Counter(0), "counter");
        var result = await app.RunAsync(context, new Budget { MaxRuns = 3 });

        Assert.Equal(RunOutcome.BudgetRunsExceeded, result.Outcome);
        Assert.Equal(3, result.Runs);
        Assert.Equal(3, result.Require<Counter>().Data.Value);
        Assert.NotEmpty(context.PendingEvents);
    }

    [Fact]
    public async Task MaxIterations_Budget_Stops_A_Cycle()
    {
        var flow = new Flow("cycle-iterations");
        var counter = flow.Input<Counter>();
        var loop = flow.Node<Counter>("loop",
            ctx => NodeOutput.Updated<Counter>("counter",
                new Counter(ctx.Value<Counter>("counter").Value + 1)),
            new Dictionary<string, Port> { ["counter"] = counter.Changed() });
        flow.Output(loop);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Counter(0), "counter");
        var result = await app.RunAsync(context, new Budget { MaxIterations = 2 });

        Assert.Equal(RunOutcome.IterationsExhausted, result.Outcome);
        Assert.Equal(2, result.Runs);
        Assert.Equal(2, result.Require<Counter>().Data.Value);
    }

    [Fact]
    public async Task MaxDuration_Cancels_InFlight_Work_Without_Committing()
    {
        var flow = new Flow("slow");
        var seed = flow.Input<Seed>();
        var slow = flow.Node<Slow>("slow", async ctx =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ctx.CancellationToken);
            return new Slow("done");
        }, new Dictionary<string, Port> { ["seed"] = seed });
        flow.Output(slow);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var result = await app.RunAsync(context,
            new Budget { MaxDuration = TimeSpan.FromMilliseconds(80) });

        Assert.Equal(RunOutcome.BudgetTimeExceeded, result.Outcome);
        Assert.Null(result.Latest<Slow>());
        Assert.Equal(0, context.Version);
    }

    [Fact]
    public async Task IsolateErrors_Keeps_Healthy_Siblings_And_Counts_Failures()
    {
        var flow = new Flow("isolate");
        var seed = flow.Input<Seed>();
        flow.Node<Answer>("boom", (Func<NodeContext, NodeOutput<Answer>>)(ctx => throw new InvalidOperationException("boom")),
            new Dictionary<string, Port> { ["seed"] = seed }, priority: 0);
        var ok = flow.Node<Answer>("ok", ctx => new Answer("ok"),
            new Dictionary<string, Port> { ["seed"] = seed }, priority: 1);
        flow.Output(ok);
        var app = flow.BuildApplication(new RunConfig { IsolateErrors = true });

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var result = await app.RunAsync(context);

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.Errors);
        Assert.Equal(2, result.Runs);
        Assert.Equal("ok", result.Require<Answer>().Data.Text);
        Assert.Equal(["ok"], context.Commits.Select(c => c.Author).ToArray());
    }

    [Fact]
    public async Task FailLoud_Aborts_Generation_Before_Any_Commit()
    {
        var flow = new Flow("fail-loud");
        var seed = flow.Input<Seed>();
        var ok = flow.Node<Answer>("ok", ctx => new Answer("ok"),
            new Dictionary<string, Port> { ["seed"] = seed }, priority: 0);
        flow.Node<Answer>("boom", (Func<NodeContext, NodeOutput<Answer>>)(ctx => throw new InvalidOperationException("boom")),
            new Dictionary<string, Port> { ["seed"] = seed }, priority: 1);
        flow.Output(ok);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var exception = await Assert.ThrowsAsync<NodeExecutionException>(() => app.RunAsync(context));

        Assert.Equal("boom", exception.NodeName);
        Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Equal(0, context.Version);
        Assert.Null(context.Latest<Answer>());
    }

    [Fact]
    public async Task Generation_Reads_One_Snapshot_And_Sees_Writes_Next_Generation()
    {
        var flow = new Flow("snapshot");
        var seed = flow.Input<Seed>();
        var a = flow.Node<Left>("a", ctx => NodeOutput.Create(new Left("x"), id: "left:1"),
            new Dictionary<string, Port> { ["seed"] = seed }, priority: 0);
        var b = flow.Node<Observation>("b", ctx =>
        {
            var saw = ctx.TryGet<Left>("left") is not null;
            return NodeOutput.Create(new Observation(saw), id: saw ? "obs:seen" : "obs:first");
        }, new Dictionary<string, Port>
        {
            ["seed"] = seed,
            ["left"] = a.Changed.Optional(),
        }, priority: 1);
        flow.Output(b);

        var result = await flow.BuildApplication().RunAsync(new Seed("go"));

        Assert.True(result.Require<Observation>().Data.Saw);
        Assert.False(result.Context.Require<Observation>("obs:first").Data.Saw);
        Assert.True(result.Context.Require<Observation>("obs:seen").Data.Saw);
        Assert.Equal(["a", "b", "b"], result.Context.Commits.Select(c => c.Author).ToArray());
    }

    [Fact]
    public async Task Parallel_Generation_Commits_In_Work_Order_And_Hash_Is_Stable()
    {
        static Flow BuildFlow()
        {
            var flow = new Flow("parallel");
            var seed = flow.Input<Seed>();
            var a = flow.Node<Marker>("a", async ctx =>
            {
                await Task.Delay(120, ctx.CancellationToken);
                return NodeOutput.Create(new Marker("a", 0), id: "marker:a");
            }, new Dictionary<string, Port> { ["seed"] = seed }, priority: 0);
            var b = flow.Node<Marker>("b", async ctx =>
            {
                await Task.Delay(10, ctx.CancellationToken);
                return NodeOutput.Create(new Marker("b", 1), id: "marker:b");
            }, new Dictionary<string, Port> { ["seed"] = seed }, priority: 1);
            var c = flow.Node<Marker>("c", async ctx =>
            {
                await Task.Delay(50, ctx.CancellationToken);
                return NodeOutput.Create(new Marker("c", 2), id: "marker:c");
            }, new Dictionary<string, Port> { ["seed"] = seed }, priority: 2);
            flow.Output(c);
            return flow;
        }

        static Context Context()
        {
            var context = new Context();
            context.Create(new Seed("go"), "seed");
            return context;
        }

        var parallel = await BuildFlow()
            .BuildApplication(new RunConfig { MaxConcurrency = 3 })
            .RunAsync(Context());
        var sequential = await BuildFlow().BuildApplication().RunAsync(Context());

        Assert.Equal(["a", "b", "c"], parallel.Context.Commits.Select(c => c.Author).ToArray());
        Assert.Equal(parallel.Hash, sequential.Hash);
        Assert.Equal(3, parallel.Context.List<Marker>().Count);
    }

    [Fact]
    public async Task Effects_Slot_Is_An_Escape_Hatch_With_Idempotent_CreateOnce()
    {
        var flow = new Flow("effects");
        var seed = flow.Input<Seed>();
        var plan = flow.Node<Planned>("plan", ctx =>
        {
            var handle = ctx.Effects.Create(new Planned("planned"), "planned:1");
            handle.Link(Relations.SupportedBy, ctx.Get<Seed>("seed"));
            if (ctx.Effects.CreateOnce(new Planned("again"), "planned:1") is not null)
            {
                throw new InvalidOperationException("CreateOnce should be idempotent");
            }
            return NodeOutput<Planned>.None;
        }, new Dictionary<string, Port> { ["seed"] = seed });
        flow.Output(plan);

        var result = await flow.BuildApplication().RunAsync(new Seed("go"));

        var planned = Assert.Single(result.Context.List<Planned>());
        Assert.Equal("planned", planned.Data.Text);
        var seedArtifact = Assert.Single(result.Context.List<Seed>());
        Assert.Contains(result.Context.Relations(sourceId: planned.Id),
            r => r.RelationName == Relations.SupportedBy && r.TargetId == seedArtifact.Id);
    }

    [Fact]
    public async Task Returned_Type_Outside_Declared_Output_Fails_Loud()
    {
        var flow = new Flow("wrong-type");
        var seed = flow.Input<Seed>();
        var bad = flow.Node<Answer>("bad", ctx =>
        {
            ctx.Effects.Create(new Extra("wrong"));
            return NodeOutput<Answer>.None;
        }, new Dictionary<string, Port> { ["seed"] = seed });
        flow.Output(bad);

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => flow.BuildApplication().RunAsync(context));
        Assert.Contains("produces Answer", exception.Message);
        Assert.Equal(0, context.Version);
    }

    private sealed record MethodSeed(string Text);
    private sealed record MethodAnswer(string Text);
    private sealed record MethodOther(string Text);

    private static NodeOutput<MethodAnswer> AskOrReplyStep(NodeContext<MethodAnswer> ctx)
    {
        var seed = ctx.Value<MethodSeed>("seed");
        if (seed.Text == "ask")
        {
            ctx.Progress("Waiting for approval…", ProgressKind.Agent);
            return ctx.Ask<MethodOther>("Approve?", QuestionKind.Approval);
        }
        ctx.Progress("Answering…");
        return new MethodAnswer("ok:" + seed.Text);
    }

    [Fact]
    public async Task Method_Group_NodeContext_Mixes_Ask_And_Typed_Return()
    {
        var flow = new Flow("method-group");
        var seed = flow.Input<MethodSeed>();
        var answer = flow.Node<MethodAnswer>("answer", AskOrReplyStep, Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();

        var answered = await app.RunAsync(new MethodSeed("go"));
        Assert.Equal("ok:go", answered.Require<MethodAnswer>().Data.Text);

        var asked = await app.RunAsync(new MethodSeed("ask"));
        var pending = Assert.Single(asked.Context.PendingQuestions());
        Assert.Equal("Approve?", pending.Data.Question);
        Assert.Equal(ArtifactTypes.IdOf<MethodOther>(), pending.Data.AnswerTypeId);
        Assert.Null(asked.Latest<MethodAnswer>());
    }

    [Fact]
    public async Task NodeContext_Outbox_And_Writes_Can_Combine_With_Reply()
    {
        var dispatched = new List<string>();
        var dispatcher = new DelegateDispatcher(action => dispatched.Add(action.Data.IdempotencyKey));
        var flow = new Flow("node-helpers");
        var seed = flow.Input<MethodSeed>();
        var answer = flow.Node<MethodAnswer>(
            "answer",
            ctx =>
            {
                var input = ctx.Get<MethodSeed>("seed");
                ctx.Progress("Queueing effects…");
                ctx.Outbox(new MethodOther("from-outbox"), "notify:go", id: "action:notify:go");
                var created = ctx.Create(new MethodAnswer("extra"), "extra:go");
                ctx.Link(created.Id, Relations.SupportedBy, input.Id);
                return new MethodAnswer("done:" + input.Data.Text);
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Dispatcher = dispatcher, Traces = true });

        var result = await app.RunAsync(new MethodSeed("go"));

        Assert.Equal("done:go", result.Require<MethodAnswer>().Data.Text);
        Assert.Equal(["notify:go"], dispatched);
        var action = result.Context.Require<PendingAction>("action:notify:go");
        Assert.Equal(ActionStatus.Dispatched, action.Data.Status);
        Assert.Equal("extra", result.Context.Require<MethodAnswer>("extra:go").Data.Text);
        Assert.Contains(result.Context.Relations(sourceId: "extra:go"),
            relation => relation.RelationName == Relations.SupportedBy);
    }

    private sealed class DelegateDispatcher(Action<Artifact<PendingAction>> dispatch) : IOutboxDispatcher
    {
        public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
        {
            dispatch(action);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Human_Output_Becomes_A_PendingQuestion_And_Resumes_After_Resolution()
    {
        var flow = new Flow("hitl");
        var question = flow.Input<Question>();
        var approve = flow.Node<Answer>("approve",
            ctx => NodeOutput.Human<Answer>("Deploy to production?", kind: QuestionKind.Approval),
            new Dictionary<string, Port> { ["question"] = question });
        var deliver = flow.Node<Delivery>("deliver",
            ctx => new Delivery(ctx.Value<Answer>("answer").Text),
            new Dictionary<string, Port> { ["answer"] = approve });
        flow.Output(deliver);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Question("ship?"), "question");
        var first = await app.RunAsync(context);
        var pending = Assert.Single(context.List<PendingQuestion>());
        Assert.Equal(QuestionStatus.Pending, pending.Data.Status);
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Null(first.Latest<Delivery>());

        context.ResolveQuestion(pending.Id, new Answer("yes"));
        var second = await app.RunAsync(context);

        var answered = context.Require<PendingQuestion>(pending.Id);
        Assert.Equal(QuestionStatus.Answered, answered.Data.Status);
        Assert.Equal("yes", second.Require<Delivery>().Data.Text);
        var answerArtifact = context.Require<Answer>($"answer:{pending.Id}");
        Assert.Equal("yes", answerArtifact.Data.Text);
        Assert.Contains(context.Relations(sourceId: answerArtifact.Id),
            r => r.RelationName == Relations.DerivedFrom && r.TargetId == pending.Id);
        var delivery = second.Require<Delivery>();
        Assert.Contains(context.Relations(sourceId: delivery.Id),
            r => r.RelationName == Relations.DerivedFrom && r.TargetId == answerArtifact.Id);
    }

    [Fact]
    public async Task Stages_Run_In_Order_And_Reopen_Earlier_Stages_On_New_Events()
    {
        var flow = new Flow("stages");
        var start = flow.Input<Start>();
        var first = flow.Stage("first", reopen: true);
        var second = flow.Stage("second");

        var f1 = first.Node<Step1>("f1", ctx => new Step1("s1"),
            new Dictionary<string, Port> { ["start"] = start });
        var s1 = second.Node<Review>("s1", ctx => new Review("r"),
            new Dictionary<string, Port> { ["step1"] = f1 });
        var f2 = first.Node<Step2>("f2", ctx => new Step2("s2"),
            new Dictionary<string, Port> { ["review"] = s1 });
        var s2 = second.Node<Done>("s2", ctx => new Done("done"),
            new Dictionary<string, Port> { ["step2"] = f2 });
        flow.Output(s2);

        var context = new Context();
        context.Create(new Start("go"), "start");
        var result = await flow.BuildApplication().RunAsync(context);

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal("done", result.Require<Done>().Data.Text);
        Assert.Equal(["f1", "s1", "f2", "s2"],
            result.Context.Commits.Select(c => c.Author).ToArray());
        var pipeline = flow.Compile();
        Assert.True(pipeline.HasStages);
    }

    [Fact]
    public async Task Flow_Preserves_Predicate_And_Lifecycle_On_Stages_With_Wake_Modes()
    {
        var flow = new Flow("staged-wake");
        var start = flow.Input<Start>();
        var prepare = flow.Stage("prepare", wake: StageWake.Context);
        var finish = flow.Stage("finish", wake: StageWake.Events);
        var p = prepare.Node<Step1>("p", ctx => new Step1("prepared"),
            new Dictionary<string, Port> { ["start"] = start });
        var f = finish.Node<Done>("f", ctx => new Done(ctx.Value<Step1>("step").Text),
            new Dictionary<string, Port> { ["step"] = p });
        flow.Output(f);

        var result = await flow.BuildApplication().RunAsync(new Start("go"));

        Assert.Equal("prepared", result.Require<Done>().Data.Text);
        Assert.Equal(["p", "f"], result.Context.Commits.Select(c => c.Author).ToArray());
    }
}
