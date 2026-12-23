using System.Diagnostics;
using Reactifact;

namespace Reactifact.Tests;

[CollectionDefinition("Telemetry", DisableParallelization = true)]
public sealed class TelemetryCollection;

[Collection("Telemetry")]
public class ObservabilityTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private sealed class SyncProgress : IProgress<ProgressEvent>
    {
        private readonly object _gate = new();
        private readonly List<ProgressEvent> _events = [];

        public IReadOnlyList<ProgressEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return _events.ToArray();
                }
            }
        }

        public void Report(ProgressEvent value)
        {
            lock (_gate)
            {
                _events.Add(value);
            }
        }
    }

    private sealed class ThrowingProgress : IProgress<ProgressEvent>
    {
        public void Report(ProgressEvent value) => throw new InvalidOperationException("sink down");
    }

    private static Flow BuildFlow()
    {
        var flow = new Flow("progress");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text + "!"),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public async Task Progress_Reports_Run_Generation_And_Node_Lifecycle_In_Order()
    {
        var sink = new SyncProgress();
        var app = BuildFlow().BuildApplication(new RunConfig { Progress = sink });

        var result = await app.RunAsync(new Seed("go"));

        var events = sink.Events;
        Assert.Equal(
            [
                ProgressKind.RunStarted,
                ProgressKind.GenerationStarted,
                ProgressKind.NodeStarted,
                ProgressKind.NodeCompleted,
                ProgressKind.GenerationCompleted,
                ProgressKind.GenerationStarted,
                ProgressKind.GenerationCompleted,
                ProgressKind.RunCompleted,
            ],
            events.Select(evt => evt.Kind).ToArray());
        Assert.All(events, evt => Assert.Equal("progress", evt.Flow));
        Assert.All(events, evt => Assert.NotEqual(default, evt.Timestamp));

        Assert.Equal(0, events[0].Generation);
        Assert.Equal(1, events[1].Generation);
        var nodeStarted = events[2];
        Assert.Equal("answer", nodeStarted.Node);
        Assert.Null(nodeStarted.Stage);
        Assert.Equal(1, nodeStarted.Generation);
        var nodeCompleted = events[3];
        Assert.True(nodeCompleted.Succeeded);
        Assert.True(nodeCompleted.Committed);
        Assert.Null(nodeCompleted.Error);
        Assert.Equal("committed", nodeCompleted.Message);
        Assert.Equal("scheduled=1, committed=1", events[4].Message);
        Assert.Equal("scheduled=0, committed=0", events[6].Message);
        var runCompleted = events[7];
        Assert.True(runCompleted.Succeeded);
        Assert.Equal(result.Hash, runCompleted.Hash);
        Assert.Equal("Completed", runCompleted.Message);
    }

    [Fact]
    public async Task Progress_Reports_Isolated_Node_Failures()
    {
        var sink = new SyncProgress();
        var flow = new Flow("progress-errors");
        var seed = flow.Input<Seed>();
        flow.Node<Answer>("boom", (Func<NodeContext, NodeOutput<Answer>>)(ctx =>
                throw new InvalidOperationException("boom")),
            Inputs.Of(("seed", seed)), priority: 0);
        var ok = flow.Node<Answer>("ok", ctx => new Answer("ok"),
            Inputs.Of(("seed", seed)), priority: 1);
        flow.Output(ok);
        var app = flow.BuildApplication(new RunConfig
        {
            Progress = sink,
            IsolateErrors = true,
        });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var completed = sink.Events.Where(evt => evt.Kind == ProgressKind.NodeCompleted).ToArray();
        Assert.Equal(2, completed.Length);
        var boom = completed.Single(evt => evt.Node == "boom");
        Assert.False(boom.Succeeded);
        Assert.False(boom.Committed);
        Assert.Equal("boom", boom.Error);
        Assert.Equal("failed", boom.Message);
        var okEvent = completed.Single(evt => evt.Node == "ok");
        Assert.True(okEvent.Succeeded);
        Assert.True(okEvent.Committed);
        Assert.True(sink.Events[^1].Succeeded);
    }

    [Fact]
    public async Task Throwing_Progress_Sink_Never_Breaks_The_Run()
    {
        var app = BuildFlow().BuildApplication(new RunConfig { Progress = new ThrowingProgress() });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal("go!", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Node_Progress_Publishes_Ephemeral_Status_Events_With_Data()
    {
        var flow = new Flow("progress-events");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "work",
            ctx =>
            {
                ctx.Progress("Looking up the order…");
                ctx.Progress("Running tool get_order…", ProgressKind.Tool, new Dictionary<string, object?>
                {
                    ["tool"] = "get_order",
                    ["group"] = "orders",
                });
                return new Answer(ctx.Value<Seed>(seed).Text);
            },
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var progress = new SyncProgress();

        var result = await flow.BuildApplication().RunAsync(new Seed("go"), budget: null, progress: progress);

        Assert.Equal("go", result.Require<Answer>().Data.Text);
        var status = Assert.Single(progress.Events, e => e.Kind == ProgressKind.Status && e.Message == "Looking up the order…");
        Assert.Equal("work", status.Node);
        Assert.Equal("progress-events", status.Flow);
        var tool = Assert.Single(progress.Events, e => e.Kind == ProgressKind.Tool && e.Message == "Running tool get_order…");
        Assert.Equal("get_order", tool.Data!["tool"]);
        Assert.Equal("orders", tool.Data["group"]);
    }

    [Fact]
    public async Task Activities_Form_Run_Generation_Node_Hierarchy_With_Tags()
    {
        var collected = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ReactifactTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (collected)
                {
                    collected.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var app = BuildFlow().BuildApplication(new RunConfig { Traces = true });
        var result = await app.RunAsync(new Seed("go"));

        Activity[] activities;
        lock (collected)
        {
            activities = collected
                .Where(activity => Equals(activity.GetTagItem(ReactifactTelemetry.FlowTag), "progress"))
                .ToArray();
        }

        var run = Assert.Single(activities, activity => activity.OperationName == "reactifact.run");
        var node = Assert.Single(activities, activity => activity.OperationName == "reactifact.node");
        var generations = activities.Where(activity => activity.OperationName == "reactifact.generation").ToArray();
        Assert.Equal(2, generations.Length);
        var firstGeneration = generations.Single(activity => Equals(activity.GetTagItem(ReactifactTelemetry.GenerationTag), 1));

        Assert.Equal("progress", run.GetTagItem(ReactifactTelemetry.FlowTag));
        Assert.Equal("Completed", run.GetTagItem(ReactifactTelemetry.OutcomeTag));
        Assert.Equal(result.Runs, run.GetTagItem(ReactifactTelemetry.RunsTag));
        Assert.Equal(result.Iterations, run.GetTagItem(ReactifactTelemetry.IterationsTag));
        Assert.Equal(result.Errors, run.GetTagItem(ReactifactTelemetry.ErrorsTag));
        Assert.Equal(result.Hash, run.GetTagItem(ReactifactTelemetry.HashTag));
        Assert.Null(run.ParentId);

        Assert.Equal(run.SpanId, firstGeneration.ParentSpanId);
        Assert.Equal(1, firstGeneration.GetTagItem(ReactifactTelemetry.GenerationTag));
        Assert.Equal(1, firstGeneration.GetTagItem(ReactifactTelemetry.EventsTag));
        Assert.Equal(1, firstGeneration.GetTagItem(ReactifactTelemetry.ScheduledTag));
        Assert.Equal(1, firstGeneration.GetTagItem(ReactifactTelemetry.CommittedTag));

        Assert.Equal(firstGeneration.SpanId, node.ParentSpanId);
        Assert.Equal("answer", node.GetTagItem(ReactifactTelemetry.NodeTag));
        Assert.Equal("Create", node.GetTagItem(ReactifactTelemetry.OutputKindTag));
        Assert.Equal(true, node.GetTagItem(ReactifactTelemetry.SucceededTag));
        Assert.Equal("ArtifactCreated", node.GetTagItem(ReactifactTelemetry.TriggerTag));
        Assert.Equal(ActivityStatusCode.Unset, node.Status);
    }

    [Fact]
    public async Task Failed_Node_Activity_Is_Marked_As_Error_With_Isolation_Tag()
    {
        var collected = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ReactifactTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (collected)
                {
                    collected.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        var flow = new Flow("activity-errors");
        var seed = flow.Input<Seed>();
        flow.Node<Answer>("boom", (Func<NodeContext, NodeOutput<Answer>>)(ctx =>
                throw new InvalidOperationException("boom")),
            Inputs.Of(("seed", seed)), priority: 0);
        var ok = flow.Node<Answer>("ok", ctx => new Answer("ok"),
            Inputs.Of(("seed", seed)), priority: 1);
        flow.Output(ok);

        await flow.BuildApplication(new RunConfig { IsolateErrors = true }).RunAsync(new Seed("go"));

        Activity[] activities;
        lock (collected)
        {
            activities = collected
                .Where(activity => Equals(activity.GetTagItem(ReactifactTelemetry.FlowTag), "activity-errors"))
                .ToArray();
        }
        var boom = activities.Single(activity =>
            activity.OperationName == "reactifact.node" &&
            Equals(activity.GetTagItem(ReactifactTelemetry.NodeTag), "boom"));
        Assert.Equal(ActivityStatusCode.Error, boom.Status);
        Assert.Equal(false, boom.GetTagItem(ReactifactTelemetry.SucceededTag));
        Assert.Equal(true, boom.GetTagItem(ReactifactTelemetry.IsolatedTag));
        Assert.Equal("boom", boom.GetTagItem(ReactifactTelemetry.ErrorTag));
    }
}
