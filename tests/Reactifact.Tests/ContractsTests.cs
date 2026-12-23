using System.Text.Json;
using Reactifact;

namespace Reactifact.Tests;

public class ContractsTests
{
    private sealed record Question(string Text);
    private sealed record ContextDoc(string Text);
    private sealed record Facts(int Length);
    private sealed record Answer(string Text);

    private static Flow BuildFlow()
    {
        var flow = new Flow("contracts");
        var question = flow.Input<Question>("question");
        var contextDoc = flow.Input<ContextDoc>("context");

        var extract = flow.Stage("extract", reopen: false, wake: StageWake.Context);
        var facts = extract.Node<Facts>(
            "extract_facts",
            ctx => new Facts(ctx.Value<Question>(question).Text.Length),
            Inputs.Of(("question", question.Where(q => q.Text.Length > 0))),
            priority: 1);

        var answer = extract.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Facts>(facts).Length + ":" + ctx.Value<ContextDoc>(contextDoc).Text),
            Inputs.Of(
                ("facts", facts),
                ("context", contextDoc.Readonly()),
                ("optional", contextDoc.Readonly().Optional())),
            provenance: null,
            priority: 2);
        flow.Output(answer);
        return flow;
    }

    [Fact]
    public void Wiring_Report_Derives_Inputs_Nodes_Stages_And_Edges()
    {
        var wiring = BuildFlow().Wiring();

        Assert.Equal("contracts", wiring.Flow);
        Assert.Equal(2, wiring.Inputs.Count);
        Assert.Contains(wiring.Inputs, input => input.Type == ArtifactTypes.IdOf(typeof(Question)) && input.Name == "question");
        Assert.Equal(ArtifactTypes.IdOf(typeof(Answer)), Assert.Single(wiring.Outputs).Type);
        Assert.Equal("answer", wiring.Outputs[0].SourceNode);

        var stage = Assert.Single(wiring.Stages);
        Assert.Equal("extract", stage.Name);
        Assert.Equal(StageWake.Context, stage.Wake);
        Assert.False(stage.Reopen);
        Assert.Equal(["extract_facts", "answer"], stage.Nodes.ToArray());

        var factsNode = wiring.Nodes.Single(node => node.Name == "extract_facts");
        Assert.Equal(ArtifactTypes.IdOf(typeof(Facts)), factsNode.Produces);
        Assert.Equal("extract", factsNode.Stage);
        Assert.Equal(1, factsNode.Priority);
        Assert.Equal(Relations.DerivedFrom, factsNode.Provenance);
        var questionBinding = Assert.Single(factsNode.Inputs);
        Assert.Equal("question", questionBinding.Name);
        Assert.Equal(PortEvent.Created, questionBinding.Event);
        Assert.True(questionBinding.Trigger);
        Assert.False(questionBinding.Optional);
        Assert.False(questionBinding.Many);
        Assert.False(questionBinding.Debounced);
        Assert.False(questionBinding.IncludeSubclasses);

        var answerNode = wiring.Nodes.Single(node => node.Name == "answer");
        Assert.Null(answerNode.Provenance);
        Assert.Equal(3, answerNode.Inputs.Count);
        var contextBinding = answerNode.Inputs.Single(binding => binding.Name == "context");
        Assert.False(contextBinding.Trigger);
        Assert.True(answerNode.Inputs.Single(binding => binding.Name == "optional").Optional);
    }

    [Fact]
    public void Wiring_Edges_Connect_Inputs_And_Producing_Nodes_To_Target_Bindings()
    {
        var wiring = BuildFlow().Wiring();

        Assert.Equal(2, wiring.Edges.Count);

        var fromInput = wiring.Edges.Single(edge => edge.ToNode == "extract_facts");
        Assert.Null(fromInput.FromNode);
        Assert.Equal(ArtifactTypes.IdOf(typeof(Question)), fromInput.Type);
        Assert.Equal("question", fromInput.Binding);
        Assert.Equal(PortEvent.Created, fromInput.Event);

        // Only trigger bindings become wake edges; read-only bindings are inputs, not edges.
        var fromNode = Assert.Single(wiring.Edges, edge => edge.ToNode == "answer");
        Assert.Equal("extract_facts", fromNode.FromNode);
        Assert.Equal(ArtifactTypes.IdOf(typeof(Facts)), fromNode.Type);
        Assert.Equal("facts", fromNode.Binding);
    }

    [Fact]
    public void Wiring_Report_Roundtrips_Through_Json()
    {
        var flow = BuildFlow();
        var json = flow.WiringJson();
        using var document = JsonDocument.Parse(json);
        Assert.Equal("contracts", document.RootElement.GetProperty("flow").GetString());
        Assert.Equal(2, document.RootElement.GetProperty("nodes").GetArrayLength());
        Assert.Equal(2, document.RootElement.GetProperty("edges").GetArrayLength());

        var roundtrip = JsonSerializer.Deserialize<WiringReport>(json, JsonDefaults.Options);
        Assert.NotNull(roundtrip);
        Assert.Equal(json, JsonSerializer.Serialize(roundtrip, JsonDefaults.Options));
        Assert.Equal(flow.WiringJson(), flow.Compile().WiringJson());
    }
}
