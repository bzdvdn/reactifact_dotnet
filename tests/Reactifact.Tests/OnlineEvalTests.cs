using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using System.Text.Json;
using Reactifact;
using Reactifact.AspNetCore;

namespace Reactifact.Tests;

public class OnlineEvalTests
{
    private sealed record Question(string Text);
    private sealed record Answer(string Text);

    private static async Task<(InMemoryTraceStore Store, Flow Flow)> RunFlowAsync(params string[] inputs)
    {
        var flow = new Flow("online-eval-test");
        var question = flow.Input<Question>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer("reply:" + ctx.Value<Question>(question).Text),
            Inputs.Of(("question", question)));
        flow.Output(answer);
        var store = new InMemoryTraceStore();
        var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = store });
        foreach (var input in inputs)
        {
            await app.RunAsync(new Question(input));
        }
        return (store, flow);
    }

    [Fact]
    public async Task OnlineEvaluator_Scores_Samples_Annotates_And_Reports()
    {
        var (store, _) = await RunFlowAsync("one", "two");
        var seen = new List<OnlineReport>();
        var config = new OnlineEvalConfig
        {
            Evaluators =
            [
                OnlineMetrics.OutputPresent(),
                OnlineMetrics.NoErrors(),
            ],
            SampleRate = 1.0,
            Tag = "eval",
            FailureTag = "eval:failed",
            Annotate = true,
        };
        var evaluator = new OnlineEvaluator(store, config, seen.Add);
        var report = await evaluator.RunOnceAsync();
        Assert.Equal(2, report.Sampled);
        Assert.Equal(2, report.Evaluated);
        Assert.Equal(0, report.Failed);
        Assert.Equal(0, report.Skipped);
        Assert.Equal(2, report.Annotated);
        Assert.Equal(1.0, report.Overall, 3);
        Assert.Equal(1.0, report.Aggregate()["no_errors"]);
        Assert.Equal(1.0, report.Aggregate()["output_present[answer]"]);
        Assert.Same(report, evaluator.LastReport);
        Assert.Single(seen);
        var review = store;
        Assert.Equal(2, review.ListTags().Single(tag => tag.Name == "eval").Count);
        Assert.All(store.List(), trace => Assert.Contains(review.Annotations(trace.Id), item => item.Tag == "eval"));
        var json = report.ToJson();
        using var document = JsonDocument.Parse(json);
        Assert.Equal(2, document.RootElement.GetProperty("sampled").GetInt32());
        Assert.Contains("online eval", report.Render());

        var failing = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators =
            [
                new OnlineEvalMetric("always_zero", _ => 0.0),
                new OnlineEvalMetric("skipped", _ => null),
            ],
            SampleRate = 1.0,
            Annotate = true,
            Tag = "eval-pass",
            FailureTag = "eval:failed",
        });
        var failingReport = await failing.RunOnceAsync();
        Assert.Equal(2, failingReport.Failed);
        Assert.Equal(0, failingReport.Skipped);
        Assert.Equal(1, failingReport.Results[0].Skipped.Count(item => item == "skipped"));
        Assert.Equal(2, failingReport.Annotated);
        Assert.Equal(2, store.ListTags().Single(tag => tag.Name == "eval:failed").Count);

        var onlySkipped = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.TrajectoryMatch(referenceKey: "missing")],
            SampleRate = 1.0,
            Annotate = false,
        });
        var skippedReport = await onlySkipped.RunOnceAsync();
        Assert.Equal(2, skippedReport.Skipped);
        Assert.Equal(0, skippedReport.Evaluated);

        var filtered = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.OutputPresent()],
            SampleRate = 1.0,
            Tags = ["eval-pass"],
            Annotate = false,
        });
        Assert.Equal(0, (await filtered.RunOnceAsync()).Sampled);
        var tagged = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.OutputPresent()],
            SampleRate = 1.0,
            Tags = ["eval"],
            Annotate = false,
        });
        Assert.Equal(2, (await tagged.RunOnceAsync()).Sampled);
        Assert.Throws<ArgumentException>(() => new OnlineEvaluator(store, new OnlineEvalConfig()));
        Assert.Throws<ArgumentException>(() => new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.NoErrors()],
            Strategy = "bad",
        }));
    }

    [Fact]
    public async Task OnlineMetrics_TrajectoryMatch_And_Context_Outputs_Work()
    {
        var trace = new RunTrace
        {
            Id = "run:traj",
            Spans =
            [
                new NodeSpan { Node = "plan", Trigger = new TraceEvent(EventType.ArtifactCreated, "Question", "q1") },
                new NodeSpan { Node = "answer", Trigger = new TraceEvent(EventType.ArtifactCreated, "Answer", "a1") },
            ],
        };
        var input = new OnlineEvalInput
        {
            TraceId = trace.Id,
            Trace = trace,
            ReferenceOutputs = new Dictionary<string, object?>
            {
                ["trajectory"] = new[] { "plan", "answer" },
                ["events"] = new[] { "artifact_created", "artifact_created" },
            },
        };
        Assert.Equal(1.0, OnlineMetrics.TrajectoryMatch().Evaluate(input));
        Assert.Equal(0.0, OnlineMetrics.TrajectoryMatch("strict").Evaluate(new OnlineEvalInput
        {
            TraceId = trace.Id,
            Trace = trace,
            ReferenceOutputs = new Dictionary<string, object?> { ["trajectory"] = new[] { "answer", "plan" } },
        }));
        Assert.Equal(1.0, OnlineMetrics.TrajectoryMatch("unordered").Evaluate(new OnlineEvalInput
        {
            TraceId = trace.Id,
            Trace = trace,
            ReferenceOutputs = new Dictionary<string, object?> { ["trajectory"] = new[] { "answer", "plan" } },
        }));
        Assert.Equal(1.0, OnlineMetrics.TrajectoryMatch("superset").Evaluate(new OnlineEvalInput
        {
            TraceId = trace.Id,
            Trace = trace,
            ReferenceOutputs = new Dictionary<string, object?> { ["trajectory"] = new[] { "answer" } },
        }));
        Assert.Equal(0.0, OnlineMetrics.TrajectoryMatch("subset").Evaluate(new OnlineEvalInput
        {
            TraceId = trace.Id,
            Trace = trace,
            ReferenceOutputs = new Dictionary<string, object?> { ["trajectory"] = new[] { "answer" } },
        }));
        Assert.Equal(1.0, OnlineMetrics.TrajectoryMatch(steps: "events", referenceKey: "events").Evaluate(input));
        Assert.Null(OnlineMetrics.TrajectoryMatch().Evaluate(new OnlineEvalInput { TraceId = trace.Id, Trace = trace }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OnlineMetrics.TrajectoryMatch("bad"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OnlineMetrics.TrajectoryMatch(steps: "bad"));

        var (store, flow) = await RunFlowAsync("context question");
        var run = store.Latest()!;
        var provider = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators =
            [
                new OnlineEvalMetric("context_answer", candidate =>
                    candidate.Context is null ? null : 1.0),
                OnlineMetrics.OutputPresent(),
            ],
            SampleRate = 1.0,
            Outcome = RunOutcome.Completed,
            SessionId = run.SessionId,
            ContextProvider = _ =>
            {
                var context = new Context();
                context.Create(new Answer("context"));
                return context;
            },
            Annotate = false,
        });
        var report = await provider.RunOnceAsync();
        Assert.Equal(1, report.Sampled);
        Assert.Equal(1, report.Evaluated);
        Assert.Equal(2, report.Results[0].Metrics.Count);
        Assert.Equal(0, report.Failed);
        Assert.Equal(1.0, report.Overall);
        _ = flow;
    }

    [Fact]
    public async Task OnlineEval_Endpoints_And_Forever_Loop_Work()
    {
        var (store, _) = await RunFlowAsync("endpoint");
        var evaluator = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.OutputPresent(), OnlineMetrics.NoErrors()],
            SampleRate = 1.0,
            Annotate = false,
        });
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapOnlineEval(evaluator);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            var missing = await client.GetAsync("/api/evals/report");
            Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
            var runResponse = await client.PostAsync("/api/evals/run", null);
            runResponse.EnsureSuccessStatusCode();
            using var runJson = JsonDocument.Parse(await runResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, runJson.RootElement.GetProperty("sampled").GetInt32());
            var report = await client.GetStringAsync("/api/evals/report");
            Assert.Contains("\"evaluated\":1", report);
            var summary = await client.GetStringAsync("/api/evals/summary");
            Assert.Contains("\"overall\":1", summary);
        }
        finally
        {
            await app.StopAsync();
        }
        var loops = 0;
        var loopEvaluator = new OnlineEvaluator(store, new OnlineEvalConfig
        {
            Evaluators = [OnlineMetrics.OutputPresent()],
            SampleRate = 1.0,
            Annotate = false,
        }, _ => Interlocked.Increment(ref loops));
        await loopEvaluator.RunForeverAsync(TimeSpan.Zero, maxBatches: 3);
        Assert.Equal(3, loops);
    }
}
