using Reactifact;
using Reactifact.AI;

namespace Reactifact.Tests;

public class NodeBinderTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record OtherAnswer(string Text);

    private sealed class Greeter(string prefix)
    {
        public string Prefix { get; } = prefix;
        public string Greet(string name) => Prefix + ":" + name;
    }

    private sealed class SyncProgress : IProgress<ProgressEvent>
    {
        public List<ProgressEvent> Events { get; } = [];

        public void Report(ProgressEvent value) => Events.Add(value);
    }

    private sealed class ListDispatcher(List<string> keys) : IOutboxDispatcher
    {
        public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
        {
            keys.Add(action.Data.IdempotencyKey);
            return ValueTask.CompletedTask;
        }
    }

    [Node]
    private static async Task<Answer> InjectedStep(
        [FromInput("seed")] Artifact<Seed> seedArtifact,
        Seed seed,
        Greeter greeter,
        Progress progress,
        IProgress<string> statuses,
        CancellationToken cancellationToken)
    {
        progress.Report("Binding inputs…", ProgressKind.Agent);
        statuses.Report("Calling greeter…");
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(seedArtifact.Data, seed);
        return new Answer(greeter.Greet(seed.Text));
    }

    [Node]
    private static async Task<NodeOutput<Answer>> AskOrOutboxStep(
        Seed seed,
        Human<Answer> human,
        Outbox outbox,
        Progress progress,
        Greeter greeter,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (seed.Text == "ask")
        {
            progress.Report("Waiting for approval…");
            return human.Ask<OtherAnswer>(
                "Approve?",
                QuestionKind.Approval,
                notes: new Dictionary<string, object?> { ["seed"] = seed.Text },
                id: "question:ask");
        }
        progress.Report("Queueing notification…");
        outbox.Enqueue(new OtherAnswer("notify:" + seed.Text), "notify:" + seed.Text);
        return new Answer(greeter.Greet(seed.Text));
    }

    [Node]
    private static async Task<Answer?> AskOrNullStep(
        Seed seed,
        Human<Answer> human,
        Progress progress,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (seed.Text == "ask")
        {
            progress.Report("Pausing with a nullable result…");
            human.Ask<OtherAnswer>(
                "Approve nullable?",
                QuestionKind.Approval,
                notes: new Dictionary<string, object?> { ["seed"] = seed.Text },
                id: "nullable-question");
            return null;
        }
        return new Answer("nullable:" + seed.Text);
    }

    [Node]
    private static int? MaybeInt(Seed seed) => seed.Text == "none" ? null : seed.Text.Length;

    [Node]
    private static Task<Answer> AttributedStep(
        [FromInput("seed")] Seed input,
        [FromService] Greeter seed,
        CancellationToken cancellationToken) =>
        Task.FromResult(new Answer(seed.Greet(input.Text)));

    private static Seed[] ManySeeds(IReadOnlyList<Artifact<Seed>> artifacts) =>
        artifacts.Select(artifact => artifact.Data with { Text = "many:" + artifact.Data.Text }).ToArray();

    private static int WrongReturnType(Seed seed) => seed.Text.Length;

    private static async Task<Answer> GenericMethod<T>(Seed seed)
    {
        await Task.Yield();
        return new Answer(seed.Text);
    }

    [Fact]
    public async Task Node_Method_Group_Injects_Inputs_Progress_Services_And_Cancellation()
    {
        var flow = new Flow("node-binder");
        var seed = flow.Input<Seed>();
        var step = flow.Node<Answer>("injected", InjectedStep, Inputs.Of(("seed", seed)));
        flow.Output(step);
        var resources = new RuntimeResources();
        resources.Register(new Greeter("hello"));
        var app = flow.BuildApplication(new RunConfig { Resources = resources });
        var progress = new SyncProgress();

        var result = await app.RunAsync(new Seed("world"), budget: null, progress: progress);

        Assert.Equal("hello:world", result.Require<Answer>().Data.Text);
        var agent = Assert.Single(progress.Events, item => item.Kind == ProgressKind.Agent);
        Assert.Equal("Binding inputs…", agent.Message);
        Assert.Equal("injected", agent.Node);
        Assert.Contains("Calling greeter…", progress.Events.Select(item => item.Message ?? ""));
    }

    [Fact]
    public async Task Node_Method_Group_Infers_Name_And_Supports_Human_And_Outbox()
    {
        var flow = new Flow("node-human-outbox");
        var seed = flow.Input<Seed>();
        var step = flow.Node<Answer>(
            AskOrOutboxStep,
            Inputs.Of(("seed", seed)));
        flow.Output(step);
        Assert.Equal(nameof(AskOrOutboxStep), step.Name);
        var dispatched = new List<string>();
        var resources = new RuntimeResources();
        resources.Register(new Greeter("ok"));
        var app = flow.BuildApplication(new RunConfig
        {
            Resources = resources,
            Dispatcher = new ListDispatcher(dispatched),
        });

        var asked = await app.RunAsync(new Seed("ask"));

        var question = Assert.Single(asked.Context.PendingQuestions());
        Assert.Equal("Approve?", question.Data.Question);
        Assert.Equal("question:ask", question.Id);
        Assert.Equal(ArtifactTypes.IdOf<OtherAnswer>(), question.Data.AnswerTypeId);
        Assert.Equal("ask", question.Data.Notes!["seed"]);
        Assert.Null(asked.Latest<Answer>());

        var answered = await app.RunAsync(new Seed("ship"));

        Assert.Equal("ok:ship", answered.Require<Answer>().Data.Text);
        Assert.Equal(["notify:ship"], dispatched);
        Assert.Equal(ActionStatus.Dispatched, answered.Context.Require<PendingAction>("action:notify:ship").Data.Status);
    }

    [Fact]
    public async Task Node_Method_Nullable_Return_Maps_Null_To_None_And_Keeps_Ask_Effect()
    {
        var flow = new Flow("node-nullable");
        var seed = flow.Input<Seed>();
        var step = flow.Node<Answer>("nullable", AskOrNullStep, Inputs.Of(("seed", seed)));
        flow.Output(step);
        var app = flow.BuildApplication();

        var asked = await app.RunAsync(new Seed("ask"));

        Assert.Null(asked.Latest<Answer>());
        var question = Assert.Single(asked.Context.PendingQuestions());
        Assert.Equal("nullable-question", question.Id);
        Assert.Equal("Approve nullable?", question.Data.Question);
        Assert.Equal(ArtifactTypes.IdOf<OtherAnswer>(), question.Data.AnswerTypeId);
        Assert.Equal("ask", question.Data.Notes!["seed"]);

        var answered = await app.RunAsync(new Seed("go"));
        Assert.Equal("nullable:go", answered.Require<Answer>().Data.Text);

        var intFlow = new Flow("node-nullable-value");
        var intSeed = intFlow.Input<Seed>();
        var intStep = intFlow.Node<int>("maybe-int", MaybeInt, Inputs.Of(("seed", intSeed)));
        intFlow.Output(intStep);
        var intApp = intFlow.BuildApplication();

        var none = await intApp.RunAsync(new Seed("none"));
        Assert.Null(none.Latest<int>());
        var value = await intApp.RunAsync(new Seed("abc"));
        Assert.Equal(3, value.Require<int>().Data);
    }

    [Fact]
    public async Task Node_Method_Attributes_Override_Input_And_Service_Resolution()
    {
        var flow = new Flow("node-attributes");
        var seed = flow.Input<Seed>();
        var step = flow.Node<Answer>(
            "attributed",
            AttributedStep,
            Inputs.Of(("seed", seed)));
        flow.Output(step);
        var resources = new RuntimeResources();
        resources.Register(new Greeter("service"));
        var app = flow.BuildApplication(new RunConfig { Resources = resources });

        var result = await app.RunAsync(new Seed("x"));

        Assert.Equal("service:x", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Node_Method_Can_Inject_Many_Artifacts_And_Default_Services()
    {
        var flow = new Flow("node-many");
        var seed = flow.Input<Seed>();
        var step = flow.Node<Seed[]>(
            "many",
            ManyStep,
            Inputs.Of(("seed", seed)));
        flow.Output(step);
        var app = flow.BuildApplication();

        var result = await app.RunAsync(new Seed("x"));

        Assert.Equal("many:x", Assert.Single(result.Require<Seed[]>().Data).Text);
    }

    [Node]
    private static Task<Seed[]> ManyStep(
        Seed seed,
        [FromInput("seed")] IReadOnlyList<Artifact<Seed>> artifacts,
        Greeter? optional = null)
    {
        Assert.Null(optional);
        return Task.FromResult(ManySeeds(artifacts));
    }

    [Fact]
    public void Node_Method_Binding_Errors_Are_Reported_At_Registration()
    {
        var flow = new Flow("node-errors");
        var seed = flow.Input<Seed>();

        var fromInput = Assert.Throws<InvalidOperationException>(() =>
            flow.Node<Answer>("from-input", MissingFromInputStep, Inputs.Of(("seed", seed))));
        Assert.Contains("missing", fromInput.Message);
        var returns = Assert.Throws<InvalidOperationException>(() =>
            flow.Node<Answer>("returns", WrongReturnType, Inputs.Of(("seed", seed))));
        Assert.Contains("unsupported return type", returns.Message);
    }

    private static Task<Answer> MissingFromInputStep(
        [FromInput("missing")] Seed seed) => Task.FromResult(new Answer(seed.Text));
}
