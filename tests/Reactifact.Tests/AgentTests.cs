using Microsoft.Extensions.DependencyInjection;
using Reactifact;

namespace Reactifact.Tests;

public class AgentTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Notification(string Message);

    private interface IGreeter
    {
        string Greet(string name);
    }

    private interface IMissing
    {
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
        private readonly List<Artifact<PendingAction>> _dispatched = [];

        public Func<Artifact<PendingAction>, Exception?>? FailWith { get; set; }

        public IReadOnlyList<Artifact<PendingAction>> Dispatched
        {
            get
            {
                lock (_gate)
                {
                    return _dispatched.ToArray();
                }
            }
        }

        public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _dispatched.Add(action);
            }
            if (FailWith?.Invoke(action) is { } exception)
            {
                throw exception;
            }
            return ValueTask.CompletedTask;
        }
    }

    private static Flow BuildGreetingFlow()
    {
        var flow = new Flow("di");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.GetService<IGreeter>().Greet(ctx.Value<Seed>(seed).Text)),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    private static Flow BuildNotificationFlow()
    {
        var flow = new Flow("outbox");
        var seed = flow.Input<Seed>();
        var trigger = seed.Changed();
        var notify = flow.Node<Notification>(
            "notify",
            ctx => NodeOutput.Outbox(
                new Notification("notify:" + ctx.Value<Seed>(trigger).Text),
                idempotencyKey: "notify:1"),
            Inputs.Of(("seed", trigger)));
        flow.Output(notify);
        return flow;
    }

    [Fact]
    public async Task Services_Are_Resolved_By_NodeContext()
    {
        using var provider = new ServiceCollection()
            .AddSingleton<IGreeter, HelloGreeter>()
            .BuildServiceProvider();
        var app = BuildGreetingFlow().BuildApplication(new RunConfig { Services = provider });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal("hello:go", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Application_Override_And_WithServices_Replace_Resolved_Collaborators()
    {
        using var provider = new ServiceCollection()
            .AddSingleton<IGreeter, HelloGreeter>()
            .BuildServiceProvider();
        var app = BuildGreetingFlow().BuildApplication(new RunConfig { Services = provider });
        var overridden = app.Override<IGreeter>(new ShoutGreeter());

        Assert.Equal("hello:go", (await app.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);
        Assert.Equal("HEY:GO", (await overridden.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);
        Assert.Equal("hello:go", (await app.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);

        using var otherProvider = new ServiceCollection()
            .AddSingleton<IGreeter>(new ShoutGreeter())
            .BuildServiceProvider();
        var replaced = app.WithServices(otherProvider);
        Assert.Equal("HEY:GO", (await replaced.RunAsync(new Seed("go"))).Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Missing_Service_Fails_Loud_With_NodeExecutionException()
    {
        var flow = new Flow("di-missing");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.GetService<IMissing>().ToString() ?? ""),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);

        var exception = await Assert.ThrowsAsync<NodeExecutionException>(() =>
            flow.BuildApplication().RunAsync(new Seed("go")));

        var missing = Assert.IsType<MissingResourceException>(exception.InnerException);
        Assert.Equal(typeof(IMissing), missing.ServiceType);
        Assert.Contains("required service 'IMissing'", exception.Message);
    }

    [Fact]
    public async Task TryGetService_Returns_Null_When_Not_Registered()
    {
        var flow = new Flow("di-optional");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.TryGetService<IMissing>() is null ? "none" : "some"),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);

        var result = await flow.BuildApplication().RunAsync(new Seed("go"));

        Assert.Equal("none", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Outbox_Commits_A_PendingAction_And_Dispatches_It_Once()
    {
        var dispatcher = new RecordingDispatcher();
        var app = BuildNotificationFlow().BuildApplication(new RunConfig { Dispatcher = dispatcher });

        var result = await app.RunAsync(new Seed("hi"));

        var dispatched = Assert.Single(dispatcher.Dispatched);
        Assert.Equal("action:notify:1", dispatched.Id);
        var dispatchedPayload = Assert.IsType<Notification>(dispatched.Data.Payload);
        Assert.Equal("notify:hi", dispatchedPayload.Message);
        var action = result.Context.Require<PendingAction>("action:notify:1");
        Assert.Equal(ActionStatus.Dispatched, action.Data.Status);
        Assert.Equal("notify:1", action.Data.IdempotencyKey);
        Assert.Equal("notification", action.Data.Kind);
        Assert.Equal(0, action.Data.Attempts);
        Assert.Null(action.Data.Error);
        Assert.IsType<Notification>(action.Data.Payload);
        Assert.Empty(result.Context.PendingActions());
        Assert.Empty(result.Context.PendingEvents);
        Assert.Contains(result.Context.Commits, commit => commit.Author == "outbox");
    }

    [Fact]
    public async Task Repeated_Produce_Of_The_Same_Idempotency_Key_Does_Not_Dispatch_Twice()
    {
        var dispatcher = new RecordingDispatcher();
        var app = BuildNotificationFlow().BuildApplication(new RunConfig { Dispatcher = dispatcher });
        var context = new Context();
        context.Create(new Seed("hi"), "seed");

        var first = await app.RunAsync(context);
        Assert.Single(dispatcher.Dispatched);
        var versionAfterFirst = first.Context.Require<PendingAction>("action:notify:1").Version;

        context.Touch("seed");
        var second = await app.RunAsync(context);

        Assert.Single(dispatcher.Dispatched);
        Assert.Equal(1, second.Runs);
        Assert.Equal(versionAfterFirst, second.Context.Require<PendingAction>("action:notify:1").Version);
    }

    [Fact]
    public async Task Pending_Action_Without_Dispatcher_Stays_Pending_And_Drains_On_A_Later_Run()
    {
        var flow = BuildNotificationFlow();
        var context = new Context();
        context.Create(new Seed("hi"), "seed");
        var withoutDispatcher = await flow.BuildApplication().RunAsync(context);

        Assert.Single(withoutDispatcher.Context.PendingActions());
        Assert.Equal(ActionStatus.Pending, withoutDispatcher.Context.Require<PendingAction>("action:notify:1").Data.Status);

        var dispatcher = new RecordingDispatcher();
        var withDispatcher = await flow
            .BuildApplication(new RunConfig { Dispatcher = dispatcher })
            .RunAsync(context);

        Assert.Single(dispatcher.Dispatched);
        Assert.Equal(ActionStatus.Dispatched, withDispatcher.Context.Require<PendingAction>("action:notify:1").Data.Status);
        Assert.Empty(withDispatcher.Context.PendingActions());
        Assert.Empty(withDispatcher.Context.PendingEvents);
    }

    [Fact]
    public async Task Failed_Dispatch_Is_Marked_Failed_And_Can_Be_Retried()
    {
        var dispatcher = new RecordingDispatcher
        {
            FailWith = _ => new InvalidOperationException("sink down"),
        };
        var app = BuildNotificationFlow().BuildApplication(new RunConfig { Dispatcher = dispatcher });
        var context = new Context();
        context.Create(new Seed("hi"), "seed");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunAsync(context));
        Assert.Equal("sink down", exception.Message);
        var failed = context.Require<PendingAction>("action:notify:1");
        Assert.Equal(ActionStatus.Failed, failed.Data.Status);
        Assert.Equal(1, failed.Data.Attempts);
        Assert.Equal("sink down", failed.Data.Error);

        dispatcher.FailWith = null;
        var retried = context.RetryAction("action:notify:1");
        Assert.Equal(ActionStatus.Pending, retried!.Data.Status);
        Assert.Null(retried.Data.Error);

        var result = await app.RunAsync(context);

        var action = result.Context.Require<PendingAction>("action:notify:1");
        Assert.Equal(ActionStatus.Dispatched, action.Data.Status);
        Assert.Equal(1, action.Data.Attempts);
        Assert.Null(action.Data.Error);
        Assert.Equal(2, dispatcher.Dispatched.Count);
    }
}
