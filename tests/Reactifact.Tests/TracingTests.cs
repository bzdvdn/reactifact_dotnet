using System.Text.Json;
using Reactifact;

namespace Reactifact.Tests;

public class TracingTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Counter(int Value);

    [Fact]
    public async Task Traces_Capture_Generations_Spans_Reads_Writes_And_Hash()
    {
        var flow = new Flow("traced");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text.ToUpperInvariant()),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var store = new InMemoryTraceStore();
        var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = store });

        var result = await app.RunAsync(new Seed("hello"));

        var trace = Assert.IsType<RunTrace>(result.Trace);
        Assert.Equal(trace.Id, store.Latest()!.Id);
        Assert.Single(store.List());
        Assert.Equal("traced", trace.Flow);
        Assert.Equal(result.Hash, trace.Hash);
        Assert.Equal(result.Outcome, trace.Outcome);
        Assert.Equal(result.Runs, trace.Runs);
        Assert.Equal(result.Iterations, trace.Iterations);
        Assert.Equal(result.Iterations, trace.Generations.Count);
        Assert.Equal(result.Runs, trace.Spans.Count);
        Assert.True(trace.DurationMs >= 0);

        var span = Assert.Single(trace.Spans);
        Assert.Equal(1, span.Generation);
        Assert.Equal(0, span.Index);
        Assert.Equal("answer", span.Node);
        Assert.Null(span.Stage);
        Assert.Equal(0, span.Priority);
        Assert.True(span.Succeeded);
        Assert.False(span.Isolated);
        Assert.Null(span.Error);
        Assert.Equal("Create", span.OutputKind);
        Assert.True(span.Committed);
        Assert.True(span.DurationMs >= 0);
        Assert.NotEqual(default, span.StartedAt);

        var seedArtifact = Assert.Single(result.Context.List<Seed>());
        var answerArtifact = Assert.Single(result.Context.List<Answer>());
        Assert.Equal(EventType.ArtifactCreated, span.Trigger!.Type);
        Assert.Equal(ArtifactTypes.IdOf(typeof(Seed)), span.Trigger.ArtifactType);
        Assert.Equal(seedArtifact.Id, span.Trigger.ArtifactId);
        Assert.Contains(span.Reads, read => read.Id == seedArtifact.Id &&
                                            read.Type == ArtifactTypes.IdOf(typeof(Seed)));
        Assert.Equal([answerArtifact.Id], span.Writes.ToArray());

        var firstGeneration = trace.Generations[0];
        Assert.Equal(1, firstGeneration.Index);
        Assert.Equal(1, firstGeneration.Scheduled);
        Assert.Equal(1, firstGeneration.Committed);
        Assert.Contains(firstGeneration.Events, evt => evt.ArtifactId == seedArtifact.Id);

        // The second generation drains the Answer creation event with no matching node.
        var secondGeneration = trace.Generations[1];
        Assert.Equal(0, secondGeneration.Scheduled);
        Assert.Equal(0, secondGeneration.Committed);
    }

    [Fact]
    public async Task Noop_Run_Is_Traced_As_Succeeded_But_Not_Committed()
    {
        var flow = new Flow("trace-noop");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "same",
            ctx => NodeOutput.Create(new Answer("constant"), id: "answer:const"),
            Inputs.Of(("seed", seed.Changed())));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Traces = true });

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var first = await app.RunAsync(context);
        Assert.True(Assert.Single(first.Trace!.Spans).Committed);

        context.Touch("seed");
        var second = await app.RunAsync(context);

        var span = Assert.Single(second.Trace!.Spans);
        Assert.True(span.Succeeded);
        Assert.False(span.Isolated);
        Assert.False(span.Committed);
        Assert.Empty(span.Writes);
        Assert.Equal(1, second.Trace.Runs);
        var generation = Assert.Single(second.Trace.Generations);
        Assert.Equal(1, generation.Scheduled);
        Assert.Equal(0, generation.Committed);
    }

    [Fact]
    public async Task Isolated_Failure_Is_Recorded_As_An_Error_Span_Without_Failing_The_Run()
    {
        var flow = new Flow("trace-isolate");
        var seed = flow.Input<Seed>();
        flow.Node<Answer>("boom", (Func<NodeContext, NodeOutput<Answer>>)(ctx =>
                throw new InvalidOperationException("boom")),
            Inputs.Of(("seed", seed)), priority: 0);
        var ok = flow.Node<Answer>("ok", ctx => new Answer("ok"),
            Inputs.Of(("seed", seed)), priority: 1);
        flow.Output(ok);
        var app = flow.BuildApplication(new RunConfig { Traces = true, IsolateErrors = true });

        var result = await app.RunAsync(new Seed("go"));

        var trace = Assert.IsType<RunTrace>(result.Trace);
        Assert.Equal(RunOutcome.Completed, trace.Outcome);
        Assert.Equal(1, trace.Errors);
        Assert.Equal(2, trace.Spans.Count);
        var boom = trace.Spans.Single(span => span.Node == "boom");
        Assert.False(boom.Succeeded);
        Assert.True(boom.Isolated);
        Assert.Equal("boom", boom.Error);
        Assert.False(boom.Committed);
        var okSpan = trace.Spans.Single(span => span.Node == "ok");
        Assert.True(okSpan.Succeeded);
        Assert.True(okSpan.Committed);
        Assert.Equal(["boom", "ok"], trace.Spans.Select(span => span.Node).ToArray());
    }

    [Fact]
    public async Task Traces_Are_Not_Collected_Or_Stored_When_Disabled()
    {
        var flow = new Flow("trace-off");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("answer", ctx => new Answer("x"), Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var store = new InMemoryTraceStore();
        var app = flow.BuildApplication(new RunConfig { TraceStore = store });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Null(result.Trace);
        Assert.Null(store.Latest());
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Failing_Trace_Store_Never_Breaks_The_Business_Run()
    {
        var flow = new Flow("trace-store-failure");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("answer", ctx => new Answer("done"), Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = new FailingStore() });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal("done", result.Require<Answer>().Data.Text);
        Assert.NotNull(result.Trace);
    }

    [Fact]
    public async Task RunTrace_Roundtrips_Through_Json()
    {
        var flow = new Flow("trace-json");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("answer", ctx => new Answer("x"), Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var result = await flow.BuildApplication(new RunConfig { Traces = true }).RunAsync(new Seed("go"));
        var trace = result.Trace!;

        var json = JsonSerializer.Serialize(trace, JsonDefaults.Options);
        var roundtrip = JsonSerializer.Deserialize<RunTrace>(json, JsonDefaults.Options);

        Assert.NotNull(roundtrip);
        Assert.Equal(trace.Id, roundtrip!.Id);
        Assert.Equal(trace.Hash, roundtrip.Hash);
        Assert.Equal(trace.Spans.Count, roundtrip.Spans.Count);
        Assert.Equal(trace.Spans[0].Node, roundtrip.Spans[0].Node);
        Assert.Equal(trace.Spans[0].Writes.ToArray(), roundtrip.Spans[0].Writes.ToArray());
        Assert.Equal(trace.Generations.Count, roundtrip.Generations.Count);
    }

    private sealed class FailingStore : ITraceStore
    {
        public void Save(RunTrace trace) => throw new InvalidOperationException("store down");

        public RunTrace? Latest() => null;

        public RunTrace? Get(string id) => null;

        public IReadOnlyList<RunTrace> List() => [];

        public void Clear()
        {
        }
    }
}
