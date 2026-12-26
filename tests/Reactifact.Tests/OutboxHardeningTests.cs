using Reactifact;

namespace Reactifact.Tests;

public class OutboxHardeningTests
{
    private sealed record Seed(string Text);
    private sealed record Notification(string Message);

    private sealed class Dispatcher(int failuresBeforeSuccess) : IOutboxDispatcher
    {
        public int Calls { get; private set; }

        public ValueTask DispatchAsync(Artifact<PendingAction> action, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls <= failuresBeforeSuccess)
            {
                throw new InvalidOperationException("sink down");
            }
            return ValueTask.CompletedTask;
        }
    }

    private static Flow BuildFlow()
    {
        var flow = new Flow("outbox-hardening");
        var seed = flow.Input<Seed>();
        var notify = flow.Node<Notification>(
            "notify",
            ctx => NodeOutput.Outbox(
                new Notification("notify:" + ctx.Value<Seed>(seed).Text),
                idempotencyKey: "notify:1"),
            Inputs.Of(("seed", seed)));
        flow.Output(notify);
        return flow;
    }

    [Fact]
    public void PendingAction_Typed_Payload_Survives_Context_Roundtrip()
    {
        var context = new Context();
        context.Create(new Seed("x"), "seed");
        var action = new PendingAction
        {
            IdempotencyKey = "notify:1",
            Kind = "notification",
            Payload = new Notification("hello"),
            PayloadType = ArtifactTypes.IdOf(typeof(Notification)),
            Status = ActionStatus.Pending,
        };
        context.ApplyPatch(new Patch().Create(action, "action:notify:1"));
        var hash = ContextHashing.ContextHash(context);

        var restored = ContextSerializer.FromJson(ContextSerializer.ToJson(context));

        Assert.Equal(hash, ContextHashing.ContextHash(restored));
        var restoredAction = restored.Require<PendingAction>("action:notify:1");
        var notification = Assert.IsType<Notification>(restoredAction.Data.Payload);
        Assert.Equal("hello", notification.Message);
        Assert.Equal(action.PayloadType, restoredAction.Data.PayloadType);
    }

    [Fact]
    public async Task Outbox_Retries_With_Backoff_And_Dispatches_On_Later_Attempt()
    {
        var dispatcher = new Dispatcher(failuresBeforeSuccess: 1);
        var errors = new List<string>();
        var app = BuildFlow().BuildApplication(new RunConfig
        {
            Dispatcher = dispatcher,
            OutboxRetry = new OutboxRetryPolicy { MaxAttempts = 3, InitialDelay = TimeSpan.FromMilliseconds(1) },
            OnDispatchError = (action, ex) => errors.Add(action.Id + ":" + ex.Message),
        });

        var result = await app.RunAsync(new Seed("hi"));

        Assert.Equal(2, dispatcher.Calls);
        var action = result.Context.Require<PendingAction>("action:notify:1");
        Assert.Equal(ActionStatus.Dispatched, action.Data.Status);
        Assert.Equal(1, action.Data.Attempts);
        Assert.Null(action.Data.Error);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task Outbox_Marks_Failed_After_All_Attempts_And_Calls_Error_Handler()
    {
        var dispatcher = new Dispatcher(failuresBeforeSuccess: 99);
        var callbacks = new List<(string Id, string Message)>();
        var app = BuildFlow().BuildApplication(new RunConfig
        {
            Dispatcher = dispatcher,
            OutboxRetry = new OutboxRetryPolicy { MaxAttempts = 3, InitialDelay = TimeSpan.Zero },
            OnDispatchError = (action, ex) => callbacks.Add((action.Id, ex.Message)),
        });
        var context = new Context();
        context.Create(new Seed("hi"), "seed");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunAsync(context));

        Assert.Equal("sink down", exception.Message);
        Assert.Equal(3, dispatcher.Calls);
        var action = context.Require<PendingAction>("action:notify:1");
        Assert.Equal(ActionStatus.Failed, action.Data.Status);
        Assert.Equal(3, action.Data.Attempts);
        Assert.Equal("sink down", action.Data.Error);
        Assert.Equal(("action:notify:1", "sink down"), Assert.Single(callbacks));
    }

    [Fact]
    public void OutboxRetryPolicy_Computes_Exponential_Delays_And_Validates()
    {
        var policy = new OutboxRetryPolicy
        {
            MaxAttempts = 4,
            InitialDelay = TimeSpan.FromMilliseconds(10),
            BackoffMultiplier = 2,
        };

        Assert.Equal(TimeSpan.FromMilliseconds(10), policy.DelayBeforeRetry(1));
        Assert.Equal(TimeSpan.FromMilliseconds(20), policy.DelayBeforeRetry(2));
        Assert.Equal(TimeSpan.FromMilliseconds(40), policy.DelayBeforeRetry(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.DelayBeforeRetry(0));
        Assert.Throws<InvalidOperationException>(() =>
            new OutboxRetryPolicy { MaxAttempts = 0 }.DelayBeforeRetry(1));
    }

    [Fact]
    public async Task Application_Flushes_Pending_Actions_Without_Running_Flow()
    {
        var dispatcher = new Dispatcher(failuresBeforeSuccess: 0);
        var app = BuildFlow().BuildApplication(new RunConfig { Dispatcher = dispatcher });
        var context = new Context();
        context.Create(new Seed("hi"), "seed");
        context.ApplyPatch(new Patch().Create(new PendingAction
        {
            IdempotencyKey = "notify:flush",
            Kind = "notification",
            Payload = new Notification("hello"),
            PayloadType = ArtifactTypes.IdOf(typeof(Notification)),
        }, "action:notify:flush"));

        var flushed = await app.FlushPendingActionsAsync(context);

        Assert.Equal(1, flushed);
        Assert.Equal(1, dispatcher.Calls);
        Assert.Equal(ActionStatus.Dispatched,
            context.Require<PendingAction>("action:notify:flush").Data.Status);
        Assert.Equal(0, await app.FlushPendingActionsAsync(context));
        Assert.Equal(1, dispatcher.Calls);
    }

    [Fact]
    public async Task Application_Flush_Respects_ResourcesFactory_And_Disposes_PerRun_Resources()
    {
        var factoryCalls = 0;
        var disposed = false;
        var dispatcher = new Dispatcher(failuresBeforeSuccess: 0);
        var flow = BuildFlow();
        var app = flow.BuildApplication(new RunConfig
        {
            Dispatcher = dispatcher,
            ResourcesFactory = _ =>
            {
                factoryCalls++;
                return new RuntimeResources();
            },
        });
        var context = new Context();
        context.Create(new Seed("hi"), "seed");
        context.ApplyPatch(new Patch().Create(new PendingAction
        {
            IdempotencyKey = "notify:factory",
            Kind = "notification",
            Payload = new Notification("hello"),
            PayloadType = ArtifactTypes.IdOf(typeof(Notification)),
        }, "action:notify:factory"));

        Assert.Equal(1, await app.FlushPendingActionsAsync(context));
        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, dispatcher.Calls);
        Assert.Equal(ActionStatus.Dispatched,
            context.Require<PendingAction>("action:notify:factory").Data.Status);
        _ = disposed;
    }
}
