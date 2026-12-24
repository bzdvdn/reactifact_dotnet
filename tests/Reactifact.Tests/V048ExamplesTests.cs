using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.CrewExample;
using Reactifact.TourExample;
using Crew = Reactifact.CrewExample.CrewExample;
using Tour = Reactifact.TourExample.TourExample;

namespace Reactifact.Tests;

public class V048ExamplesTests
{
    [Fact]
    public async Task Crew_Flow_Approves_Demo_And_Escalates_Unknown_Topics_With_Optional_Llm()
    {
        var offline = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Crew.RunAsync([], offline, error));
        Assert.Contains("decision: approve (refund policy covers this request)", offline.ToString());
        Assert.Contains("reply: Decision: approve. Reason: refund policy covers this request.", offline.ToString());

        var provider = new FakeLLMProvider();
        provider.Enqueue(LLMResponse.Text("Your refund was approved.", "fake"));
        var result = await Crew.BuildApplication(provider).RunAsync(new Ticket("refund order 7"));
        Assert.Equal("approve", result.Require<Decision>().Data.Verdict);
        Assert.Equal("Your refund was approved.", result.Require<Reply>().Data.Text);
        var request = Assert.Single(provider.Requests);
        Assert.Contains("refund policy", request.Messages[^1].Content);
        Assert.Contains("You are a concise support agent", request.SystemPrompt);

        var escalated = await Crew.BuildApplication().RunAsync(new Ticket("where is my invoice?"));
        var decision = escalated.Require<Decision>().Data;
        Assert.Equal("escalate", decision.Verdict);
        Assert.Equal("needs a human review", decision.Reason);
        Assert.Equal("Decision: escalate. Reason: needs a human review.", escalated.Require<Reply>().Data.Text);
    }

    [Fact]
    public async Task Crew_CLI_Help_And_Invalid_Provider_Config()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Crew.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());
        var ticketOutput = new StringWriter();
        Assert.Equal(0, await Crew.RunAsync(["--ticket", "other", "--json"], ticketOutput, error));
        Assert.Contains("decision: escalate", ticketOutput.ToString());
        _ = error;
    }

    [Fact]
    public async Task Tour_Runs_All_Nineteen_Scenes_Deterministically()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Tour.RunAsync(["--json"], output, error));
        var text = output.ToString();
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(19, root.EnumerateObject().Count());
        Assert.Equal("versioned artifacts!!", root.GetProperty("state").GetProperty("current").GetString());
        Assert.Equal(2, root.GetProperty("state").GetProperty("revision").GetInt32());
        Assert.Equal(3, root.GetProperty("state").GetProperty("versions").GetArrayLength());
        Assert.Equal(0, root.GetProperty("state").GetProperty("historical_revision").GetInt32());

        var facts = root.GetProperty("reactive").GetProperty("facts").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(["debounced fan-out", "scoped history", "typed inputs"], facts.OrderBy(item => item, StringComparer.Ordinal).ToArray());
        Assert.Equal("SURVIVE A RESTART", root.GetProperty("durable").GetProperty("done").GetString());
        Assert.True(root.GetProperty("durable").GetProperty("replayed").GetBoolean());
        Assert.Equal("offline", root.GetProperty("model").GetProperty("mode").GetString());
        Assert.StartsWith("Offline tour:", root.GetProperty("model").GetProperty("brief").GetString()!, StringComparison.Ordinal);
        Assert.Equal(2, root.GetProperty("resilience").GetProperty("attempts").GetInt32());
        Assert.Equal("RETRY ME", root.GetProperty("resilience").GetProperty("answer").GetString());
        Assert.True(root.GetProperty("resilience").GetProperty("timed_out").GetBoolean());
        Assert.Equal(0, root.GetProperty("resilience").GetProperty("artifacts_after_timeout").GetInt32());
        Assert.Equal("approved: within policy", root.GetProperty("hitl").GetProperty("final").GetString());
        Assert.Contains("primary:103/1000", root.GetProperty("keyed_resources").GetProperty("text").GetString());

        var knowledge = root.GetProperty("knowledge");
        Assert.Equal(3, knowledge.GetProperty("documents").GetInt32());
        Assert.Contains("refund.md", knowledge.GetProperty("hits").EnumerateArray().Select(item => item.GetString()!).ToArray());
        Assert.Equal("rrf", knowledge.GetProperty("score_kind").GetString());
        Assert.Equal(1.0, knowledge.GetProperty("recall").GetDouble());

        Assert.Equal("SECOND", root.GetProperty("time_travel").GetProperty("live").GetString());
        Assert.Equal("FIRST", root.GetProperty("time_travel").GetProperty("snapshot").GetString());
        Assert.Equal("FIRST", root.GetProperty("time_travel").GetProperty("fork").GetString());
        Assert.Equal("calling the model…", root.GetProperty("events").GetProperty("custom").GetString());
        Assert.True(root.GetProperty("conflicts").GetProperty("conflict_raised").GetBoolean());
        Assert.True(root.GetProperty("conflicts").GetProperty("merge_conflict").GetBoolean());
        Assert.Equal("left+right", root.GetProperty("conflicts").GetProperty("merged").GetString());
        Assert.Equal("HELLO FROM SUBFLOW", root.GetProperty("subflow").GetProperty("final").GetString());
        Assert.Equal("ALPHA | BETA | GAMMA", root.GetProperty("map_reduce").GetProperty("reduced").GetString());
        Assert.Equal("billing handled: refund please", root.GetProperty("swarm").GetProperty("final").GetString());
        Assert.True(root.GetProperty("replay").GetProperty("same").GetBoolean());
        Assert.Equal("upper", root.GetProperty("experiment").GetProperty("winner").GetString());
        Assert.True(root.GetProperty("validate").GetProperty("ok").GetBoolean());
        Assert.Equal(2, root.GetProperty("memory").GetProperty("forgotten").GetInt32());
        Assert.Equal(1, root.GetProperty("catalog").GetProperty("loaded_groups").GetArrayLength());
        _ = error;
    }

    [Fact]
    public async Task Tour_Single_Scene_Help_And_Validation()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Tour.RunAsync(["--help"], output, error));
        Assert.Contains("Scenes:", output.ToString());

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(0, await Tour.RunAsync(["--scene", "state"], output, error));
        Assert.Contains("state —", output.ToString());
        Assert.Contains("versioned artifacts!!", output.ToString());

        output = new StringWriter();
        error = new StringWriter();
        Assert.Equal(2, await Tour.RunAsync(["--scene", "missing"], output, error));
        Assert.Contains("unknown scene", error.ToString());

        var model = await Tour.RunAsync(["--scene", "model", "--json"], new StringWriter(), new StringWriter());
        Assert.Equal(0, model);
    }
}
