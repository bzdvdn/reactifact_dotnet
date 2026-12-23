using Reactifact;
using Reactifact.Demo;

namespace Reactifact.Tests;

public class DemoTests
{
    [Fact]
    public async Task Demo_Produces_The_Computed_Cited_Answer()
    {
        var result = await DemoPipeline.RunAsync();

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var answer = result.Require<Answer>().Data;
        Assert.Contains("$45,000", answer.Text);
        Assert.Contains("$40,000", answer.Text);
        Assert.Contains("+12.5%", answer.Text);
        Assert.Contains("exceeds the 10% policy threshold", answer.Text);
        Assert.Contains("CFO approval is required", answer.Text);
        Assert.Equal(["budget.csv", "transactions.csv", "policy.md"], answer.Citations.ToArray());
        Assert.Equal(45000, answer.Figures["actual"]);
        Assert.Equal(40000, answer.Figures["budget"]);

        var variance = result.Require<Variance>().Data;
        Assert.False(variance.WithinPolicy);
        Assert.Equal(0.125, variance.Pct, 10);
        Assert.Equal([45000, 12000, 15000, 18000], [
            (int)result.Require<Spend>().Data.Total,
            (int)result.Require<Spend>().Data.ByMonth["2026-04"],
            (int)result.Require<Spend>().Data.ByMonth["2026-05"],
            (int)result.Require<Spend>().Data.ByMonth["2026-06"],
        ]);
    }

    [Fact]
    public async Task Demo_Answer_Links_Back_To_Its_Evidence_And_Policy()
    {
        var result = await DemoPipeline.RunAsync();
        var context = result.Context;
        var answer = result.Require<Answer>();

        var supported = context.Related(answer.Id, Relations.SupportedBy)
            .Select(a => a.DataType.Name).ToHashSet();
        Assert.Contains("Variance", supported);
        Assert.Contains("Spend", supported);
        Assert.Contains("Policy", supported);
        Assert.Contains(context.Related(answer.Id), a => a.DataType == typeof(Question));

        var citations = context.Sources(answer).Order().ToArray();
        Assert.Equal(["budget.csv", "policy.md", "transactions.csv"], citations);

        var why = context.Why(answer);
        Assert.Contains(why, link => link.Artifact.DataType == typeof(Question));
        Assert.Contains(why, link => link.Artifact is Artifact<Table> { Data.Locator: "budget.csv" });
    }

    [Fact]
    public async Task Demo_Is_Reproducible_With_Identical_Context_Hash()
    {
        var first = await DemoPipeline.RunAsync();
        var second = await DemoPipeline.RunAsync();

        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(64, first.Hash.Length);
        Assert.Equal(first.Context.Version, second.Context.Version);
        Assert.Equal(first.Context.Commits.Select(c => c.Id), second.Context.Commits.Select(c => c.Id));
        Assert.Equal(first.Context.Commits.Select(c => c.Author), second.Context.Commits.Select(c => c.Author));
        Assert.Equal(["compute_spend", "compute_variance", "answer"],
            first.Context.Commits.Select(c => c.Author).ToArray());
    }

    [Fact]
    public async Task Demo_Exposes_Wiring_Contract_And_Run_Trace()
    {
        var flow = DemoPipeline.BuildFlow();
        var wiring = flow.Wiring();
        Assert.Equal("demo", wiring.Flow);
        Assert.Equal(3, wiring.Nodes.Count);
        Assert.Equal(3, wiring.Edges.Count);
        Assert.Equal("answer", Assert.Single(wiring.Outputs).SourceNode);
        Assert.Contains(wiring.Nodes, node => node.Name == "compute_spend" && node.Provenance is null);
        Assert.Contains("\"flow\":\"demo\"", flow.WiringJson());

        var result = await DemoPipeline.RunAsync();
        var trace = Assert.IsType<RunTrace>(result.Trace);
        Assert.Equal(result.Hash, trace.Hash);
        Assert.Equal(["compute_spend", "compute_variance", "answer"],
            trace.Spans.Select(span => span.Node).ToArray());
        Assert.All(trace.Spans, span => Assert.True(span.Committed));
        Assert.All(trace.Spans, span => Assert.True(span.Succeeded));
        Assert.Equal(3, trace.Runs);
    }

    [Fact]
    public void Demo_Flow_Describes_Its_Typed_Graph()
    {
        var flow = DemoPipeline.BuildFlow();
        Assert.Empty(flow.Validate());
        var description = flow.Describe();
        Assert.Contains("Flow 'demo'", description);
        Assert.Contains("compute_spend", description);
        Assert.Contains("compute_variance", description);
        Assert.Contains("answer", description);
        var mermaid = flow.Mermaid();
        Assert.Contains("flowchart LR", mermaid);
        Assert.Contains("node_compute_spend", mermaid);
        Assert.Contains("node_answer", mermaid);
    }
}
