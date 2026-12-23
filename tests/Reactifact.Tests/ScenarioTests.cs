using Microsoft.Extensions.DependencyInjection;
using Reactifact;

namespace Reactifact.Tests;

public class ScenarioTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Notification(string Message);

    private interface IGreeter
    {
        string Greet(string name);
    }

    private sealed class HelloGreeter : IGreeter
    {
        public string Greet(string name) => "hello:" + name;
    }

    private sealed class ShoutGreeter : IGreeter
    {
        public string Greet(string name) => "HEY:" + name.ToUpperInvariant();
    }

    private sealed class RecordingDispatcher : IOutboxDispatcher
    {
        private readonly object _gate = new();
        private readonly List<string> _keys = [];

        public IReadOnlyList<string> Keys
        {
            get
            {
                lock (_gate)
                {
                    return _keys.ToArray();
                }
            }
        }

        public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _keys.Add(action.Data.IdempotencyKey);
            }
            return ValueTask.CompletedTask;
        }
    }

    private static Application BuildGreetingApp()
    {
        var flow = new Flow("greeting");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.GetService<IGreeter>().Greet(ctx.Value<Seed>(seed).Text)),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        using var provider = new ServiceCollection()
            .AddSingleton<IGreeter, HelloGreeter>()
            .BuildServiceProvider();
        // The provider is deliberately kept alive by returning the app that owns it.
        var app = flow.BuildApplication(new RunConfig { Services = provider });
        GC.KeepAlive(provider);
        return app;
    }

    private static Flow BuildNotificationFlow()
    {
        var flow = new Flow("notify-flow");
        var seed = flow.Input<Seed>();
        var notify = flow.Node<Notification>(
            "notify",
            ctx => NodeOutput.Outbox(
                new Notification("notify:" + ctx.Value<Seed>("seed").Text),
                idempotencyKey: "notify:1"),
            Inputs.Of(("seed", seed)));
        flow.Output(notify);
        return flow;
    }

    [Fact]
    public async Task Scenario_Runs_With_Seeds_Stub_And_Expectations()
    {
        var lab = new ScenarioLab(BuildGreetingApp());

        var result = await lab.Scenario("greets with stub")
            .Seed(new Seed("world"), "seed:1")
            .Stub<IGreeter>(new ShoutGreeter())
            .Expect<Answer>(answer => answer.Data.Text == "HEY:WORLD", "stub must override base service")
            .ExpectRelation<Answer, Seed>(Relations.DerivedFrom)
            .ExpectOutcome(RunOutcome.Completed)
            .ExpectRuns(1)
            .ExpectErrors(0)
            .RunAsync();

        Assert.Equal("greets with stub", result.Name);
        Assert.NotNull(result.Run);
        Assert.Equal("HEY:WORLD", result.Context.Require<Answer>(result.Context.List<Answer>().Single().Id).Data.Text);
        Assert.NotNull(result.Trace);
        Assert.Single(result.Trace!.Spans);
        Assert.Equal("answer", result.Trace.Spans[0].Node);
        Assert.Equal(1, result.Runs);
        Assert.Contains("\"outcome\": \"Completed\"", result.GoldenJson);
        Assert.Contains("\"hash\": \"" + result.Hash + "\"", result.GoldenJson);
        Assert.DoesNotContain("createdAt", result.GoldenJson);
        Assert.DoesNotContain("durationMs", result.GoldenJson);
    }

    [Fact]
    public async Task Scenario_FaultInjection_Throws_NodeExecutionException_With_Inner_Fault()
    {
        var lab = new ScenarioLab(BuildGreetingApp());

        var result = await lab.Scenario("faulty greeter")
            .Seed(new Seed("world"))
            .Fault<IGreeter>(new InvalidOperationException("boom"))
            .ExpectException<InvalidOperationException>(exception => exception.Message == "boom")
            .ExpectException<NodeExecutionException>(exception => exception.NodeName == "answer")
            .ExpectAbsent<Answer>()
            .RunAsync();

        var error = Assert.IsType<NodeExecutionException>(result.Error);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Null(result.Run);
        Assert.Null(result.Outcome);
        Assert.Equal(0, result.Runs);
        Assert.Empty(result.Context.PendingEvents);
        Assert.Contains("\"error\": \"NodeExecutionException:", result.GoldenJson);
    }

    [Fact]
    public async Task Scenario_Aggregates_All_Expectation_Failures()
    {
        var lab = new ScenarioLab(BuildGreetingApp());

        var exception = await Assert.ThrowsAsync<ScenarioAssertionException>(() =>
            lab.Scenario("failing")
                .Seed(new Seed("world"))
                .Stub<IGreeter>(new ShoutGreeter())
                .Expect<Answer>(answer => answer.Data.Text == "nope", "custom reason")
                .ExpectAbsent<Seed>()
                .ExpectRuns(99)
                .ExpectErrors(5)
                .ExpectOutcome(RunOutcome.BudgetRunsExceeded)
                .RunAsync());

        Assert.Equal("failing", exception.Scenario);
        Assert.Equal(5, exception.Failures.Count);
        Assert.Contains(exception.Failures, failure => failure.Contains("custom reason"));
        Assert.Contains(exception.Failures, failure => failure.Contains("expected no artifact Seed"));
        Assert.Contains(exception.Failures, failure => failure.Contains("expected 99 run(s), got 1"));
        Assert.Contains(exception.Failures, failure => failure.Contains("expected 5 error(s), got 0"));
        Assert.Contains(exception.Failures, failure => failure.Contains("expected outcome BudgetRunsExceeded, got Completed"));
        Assert.NotNull(exception.Result);
        Assert.Equal("HEY:WORLD", exception.Result.Context.Latest<Answer>()!.Data.Text);
    }

    [Fact]
    public async Task Scenario_Supports_Outbox_Dispatcher_And_Action_Expectations()
    {
        var dispatcher = new RecordingDispatcher();
        var lab = new ScenarioLab(BuildNotificationFlow().BuildApplication());

        var result = await lab.Scenario("outbox scenario")
            .Seed(new Seed("hi"))
            .WithDispatcher(dispatcher)
            .Expect<PendingAction>(action =>
                action.Data.Status == ActionStatus.Dispatched &&
                action.Data.Payload is Notification notification &&
                notification.Message == "notify:hi")
            .ExpectOutcome(RunOutcome.Completed)
            .RunAsync();

        Assert.Equal(["notify:1"], dispatcher.Keys.ToArray());
        Assert.Empty(result.Context.PendingActions());
        Assert.Contains("\"status\": \"dispatched\"", result.GoldenJson);
    }

    [Fact]
    public async Task Scenario_Golden_Snapshot_Is_Deterministic_And_Detects_Drift()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-scenario-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "golden.json");
        try
        {
            var lab = new ScenarioLab(BuildGreetingApp());

            Scenario Create(string name) => lab.Scenario(name)
                .Seed(new Seed("world"))
                .Stub<IGreeter>(new ShoutGreeter())
                .Expect<Answer>(answer => answer.Data.Text == "HEY:WORLD");

            var first = await Create("golden").ExpectGolden(path, createIfMissing: true).RunAsync();
            Assert.True(File.Exists(path));
            Assert.Equal(first.GoldenJson, File.ReadAllText(path));

            var second = await Create("golden").ExpectGolden(path).RunAsync();
            Assert.Equal(first.GoldenJson, second.GoldenJson);
            Assert.Equal(first.Hash, second.Hash);

            File.AppendAllText(path, " ");
            var exception = await Assert.ThrowsAsync<ScenarioAssertionException>(() =>
                Create("golden").ExpectGolden(path).RunAsync());
            Assert.Contains(exception.Failures, failure => failure.Contains("golden mismatch"));
            Assert.Contains("REACTIFACT_UPDATE_GOLDENS", exception.Message);

            var missing = await Assert.ThrowsAsync<ScenarioAssertionException>(() =>
                Create("golden").ExpectGolden(Path.Combine(directory, "missing.json")).RunAsync());
            Assert.Contains(missing.Failures, failure => failure.Contains("golden file not found"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void ScenarioLab_Run_Configures_And_Runs_In_One_Call()
    {
        var lab = new ScenarioLab(BuildGreetingApp());

        var result = lab.Run("configured", scenario => scenario
            .Seed(new Seed("world"))
            .Stub<IGreeter>(new ShoutGreeter())
            .WithBudget(new Budget { MaxRuns = 5 })
            .Expect<Answer>(answer => answer.Data.Text == "HEY:WORLD"));

        Assert.Equal("HEY:WORLD", result.Context.Latest<Answer>()!.Data.Text);
        Assert.Equal(RunOutcome.Completed, result.Outcome);
    }
}
