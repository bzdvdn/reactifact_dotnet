using Reactifact;

namespace Reactifact.Tests;

public class FlowTests
{
    private sealed record Question(string Text);
    private sealed record Answer(string Text);
    private sealed record Other(string Text);

    [Fact]
    public async Task Minimal_Flow_Runs_And_Records_Provenance()
    {
        var flow = new Flow("qa");
        var question = flow.Input<Question>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Question>("question").Text.ToUpperInvariant()),
            new Dictionary<string, Port> { ["question"] = question });
        flow.Output(answer);

        var app = flow.BuildApplication();
        var result = await app.RunAsync(new Question("hello"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.Runs);
        var produced = Assert.Single(result.Context.List<Answer>());
        Assert.Equal("HELLO", produced.Data.Text);
        var seed = Assert.Single(result.Context.List<Question>());
        Assert.Contains(result.Context.Relations(sourceId: produced.Id),
            r => r.RelationName == Relations.DerivedFrom && r.TargetId == seed.Id);
        Assert.Equal(produced.DataType, result.Require<Answer>().DataType);
    }

    [Fact]
    public async Task Readonly_Input_Is_Resolved_But_Does_Not_Add_Default_Provenance()
    {
        var flow = new Flow("readonly");
        var question = flow.Input<Question>();
        var context = flow.Input<Other>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer($"{ctx.Value<Question>("question").Text}:{ctx.TryGet<Other>("context")?.Data.Text ?? "none"}"),
            new Dictionary<string, Port>
            {
                ["question"] = question,
                ["context"] = context.Readonly(),
            });
        flow.Output(answer);

        var initial = new Context();
        initial.Create(new Question("q"), "q");
        initial.Create(new Other("ctx"), "other");
        var result = await flow.BuildApplication().RunAsync(initial);

        var produced = Assert.Single(result.Context.List<Answer>());
        Assert.Equal("q:ctx", produced.Data.Text);
        var relations = result.Context.Relations(sourceId: produced.Id).ToList();
        Assert.Contains(relations, r => r.RelationName == Relations.DerivedFrom && r.TargetId == "q");
        Assert.DoesNotContain(relations, r => r.TargetId == "other");
    }

    [Fact]
    public void Compile_Without_Output_Fails_With_Validation_Error()
    {
        var flow = new Flow("bad");
        var question = flow.Input<Question>();
        flow.Node<Answer>("answer", ctx => new Answer("x"),
            new Dictionary<string, Port> { ["question"] = question });

        var errors = flow.Validate();
        Assert.Contains(errors, e => e.Contains("no output"));
        var exception = Assert.Throws<FlowValidationException>(() => flow.Compile());
        Assert.Contains(exception.Errors, e => e.Contains("no output"));
    }

    [Fact]
    public void Flat_And_Staged_Nodes_Cannot_Be_Mixed()
    {
        var flow = new Flow("mixed");
        var question = flow.Input<Question>();
        flow.Node<Answer>("flat", ctx => new Answer("a"),
            new Dictionary<string, Port> { ["question"] = question });
        var stage = flow.Stage("s");
        var staged = stage.Node<Answer>("staged", ctx => new Answer("b"),
            new Dictionary<string, Port> { ["question"] = question });
        flow.Output(staged);

        Assert.Contains(flow.Validate(), e => e.Contains("flat and staged"));
    }

    [Fact]
    public void Node_Without_A_Wake_Trigger_Is_Invalid()
    {
        var flow = new Flow("no-trigger");
        var question = flow.Input<Question>();
        var answer = flow.Node<Answer>("answer", ctx => new Answer("x"),
            new Dictionary<string, Port> { ["question"] = question.Readonly() });
        flow.Output(answer);

        Assert.Contains(flow.Validate(), e => e.Contains("no wake trigger"));
    }

    [Fact]
    public void Binding_A_Port_From_Another_Flow_Is_Rejected()
    {
        var flowA = new Flow("a");
        var foreign = flowA.Input<Question>();
        var flowB = new Flow("b");
        var exception = Assert.Throws<ArgumentException>(() =>
            flowB.Node<Answer>("answer", ctx => new Answer("x"),
                new Dictionary<string, Port> { ["question"] = foreign }));
        Assert.Contains("another flow", exception.Message);
    }

    [Fact]
    public void Describe_And_Mermaid_Derive_From_The_Compiled_Graph()
    {
        var flow = new Flow("qa");
        var question = flow.Input<Question>();
        var stage = flow.Stage("answer", reopen: false, wake: StageWake.Turn);
        var answer = stage.Node<Answer>("answer", ctx => new Answer("x"),
            new Dictionary<string, Port> { ["question"] = question });
        flow.Output(answer);

        var description = flow.Describe();
        Assert.Contains("Flow 'qa'", description);
        Assert.Contains("input Question", description);
        Assert.Contains("stage answer", description);
        Assert.Contains("node answer:", description);
        Assert.Contains("-> Answer", description);

        var mermaid = flow.Mermaid();
        Assert.StartsWith("flowchart LR", mermaid);
        Assert.Contains("node_answer", mermaid);
        Assert.Contains("in_Question", mermaid);
        Assert.Contains("-->", mermaid);
    }

    [Fact]
    public void Flow_Without_Nodes_Is_Invalid_Even_With_An_Input_Output()
    {
        var flow = new Flow("passthrough");
        var question = flow.Input<Question>();
        flow.Output(question);
        Assert.Contains(flow.Validate(), e => e.Contains("no nodes"));
    }
}
