using Reactifact;

namespace Reactifact.Tests;

public class TraceScenarioTests
{
    private sealed record Prompt(string Text);
    private sealed record Answer(string Text);

    private static Application BuildApp()
    {
        var flow = new Flow("trace-scenario");
        var prompt = flow.Input<Prompt>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Prompt>(prompt).Text.ToUpperInvariant()),
            Inputs.Of(("prompt", prompt)));
        flow.Output(answer);
        return flow.BuildApplication();
    }

    [Fact]
    public async Task Scenario_From_Trace_Inferred_Seeds_Save_Load_And_Verify()
    {
        var app = BuildApp();
        var run = await app.WithTraces(true).RunAsync(new Prompt("hello"));
        var trace = Assert.IsType<RunTrace>(run.Trace);
        var lab = new ScenarioLab(app);

        var scenario = lab.FromTrace(trace);

        Assert.Equal(trace.Id, scenario.TraceId);
        Assert.Equal("completed", scenario.Outcome);
        Assert.Equal(["answer"], scenario.Agents);
        Assert.Empty(scenario.Tools);
        var seed = Assert.Single(scenario.Seeds);
        Assert.Equal("hello", seed.Data.GetProperty("text").GetString());
        var verified = await scenario.VerifyAsync();
        Assert.Equal(run.Hash, verified.Hash);
        Assert.Equal(run.Outcome, verified.Outcome);

        var path = Path.Combine(Path.GetTempPath(), "reactifact-scenario-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            scenario.Save(path);
            var loaded = TraceScenario.Load(path);
            Assert.Equal(scenario.TraceId, loaded.TraceId);
            Assert.Equal(scenario.Seeds.Count, loaded.Seeds.Count);
            var reloadedResult = await loaded.VerifyAsync(lab);
            Assert.Equal(run.Hash, reloadedResult.Hash);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Scenario_From_Trace_Detects_Drift_And_Rejects_Truncated_Seeds()
    {
        var app = BuildApp();
        var run = await app.WithTraces(true).RunAsync(new Prompt("hello"));
        var trace = run.Trace!;
        var lab = new ScenarioLab(app);
        var drifted = TraceScenario.FromTrace(trace) with { Agents = ["other"] };

        var assertion = await Assert.ThrowsAsync<ScenarioAssertionException>(() => drifted.VerifyAsync(lab));
        Assert.Contains(assertion.Failures, failure => failure.Contains("agents drifted"));

        var truncated = new RunTrace
        {
            Id = "run:truncated",
            Outcome = RunOutcome.Completed,
            Spans =
            [
                new NodeSpan
                {
                    Node = "answer",
                    Succeeded = true,
                    Reads =
                    [
                        new ArtifactRef("prompt:1", ArtifactTypes.IdOf(typeof(Prompt)))
                        {
                            Version = 1,
                            OpType = "read",
                            Data = "{\"text\":\"cut…",
                        },
                    ],
                },
            ],
        };
        var error = Assert.Throws<ScenarioException>(() => TraceScenario.FromTrace(truncated));
        Assert.Contains("truncated", error.Message);

        var explicitScenario = TraceScenario.FromTrace(truncated, new Prompt("explicit"));
        Assert.Equal("explicit", Assert.Single(explicitScenario.Seeds).Data.GetProperty("text").GetString());
        var explicitRun = await explicitScenario.VerifyAsync(lab);
        Assert.Equal(RunOutcome.Completed, explicitRun.Outcome);
    }
}
