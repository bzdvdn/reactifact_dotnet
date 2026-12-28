using Reactifact;

namespace Reactifact.Tests;

public class ChangesCollaboratorTests
{
    [Fact]
    public async Task Nodes_Can_Return_Linked_And_Updated_Directly()
    {
        var flow = new Flow("linked-updated");
        var seed = flow.Input<ChangeSeed>();
        var linked = flow.Node<ChangeNote>("linked", ChangesNodeFixture.LinkedStep, Inputs.Of(("seed", seed)));
        var answer = flow.Node<ChangeAnswer>("answer", ctx =>
            NodeOutput.Create(new ChangeAnswer(ctx.Value<ChangeSeed>("seed").Text), "answer:1"),
            Inputs.Of(("seed", seed)));
        var updated = flow.Node<ChangeAnswer>("updated", ChangesNodeFixture.UpdateStep,
            Inputs.Of(("answer", answer)));
        flow.Output(linked);
        flow.Output(updated);
        var result = await flow.BuildApplication().RunAsync(new ChangeSeed("hello"));
        var note = result.Context.Latest<ChangeNote>()!;
        Assert.Equal("hello", note.Data.Text);
        var seedArtifact = result.Context.Latest<ChangeSeed>()!;
        Assert.Contains(result.Context.Relations(sourceId: note.Id),
            relation => relation.TargetId == seedArtifact.Id && relation.RelationName == Relations.DerivedFrom);
        var updatedAnswer = result.Context.Require<ChangeAnswer>("answer:1");
        Assert.Equal(2, updatedAnswer.Version);
        Assert.Equal("HELLO", updatedAnswer.Data.Text);
    }

    [Fact]
    public async Task Nodes_Can_Return_ArtifactDraft_With_Explicit_Id_And_Auto_Provenance()
    {
        var flow = new Flow("artifact-draft");
        var seed = flow.Input<ChangeSeed>();
        var draft = flow.Node<ChangeNote>("draft", ChangesNodeFixture.DraftStep, Inputs.Of(("seed", seed)));
        flow.Output(draft);

        var result = await flow.BuildApplication().RunAsync(new ChangeSeed("hello"));

        var seedArtifact = result.Context.Latest<ChangeSeed>()!;
        var note = result.Context.Require<ChangeNote>($"draft:{seedArtifact.Id}");
        Assert.Equal("hello", note.Data.Text);
        Assert.Contains(result.Context.Relations(sourceId: note.Id),
            relation => relation.RelationName == Relations.DerivedFrom &&
                        relation.TargetId == seedArtifact.Id);
    }

    [Fact]
    public async Task Node_Takes_Injected_Changes_And_Creates_Multiple_Artifacts_With_Links()
    {
        var flow = new Flow("changes");
        var seed = flow.Input<ChangeSeed>();
        var step = flow.Node<ChangeAnswer>("step", ChangesNodeFixture.Step, Inputs.Of(("seed", seed)));
        flow.Output(step);
        var app = flow.BuildApplication();

        var result = await app.RunAsync(new ChangeSeed("hello"));

        Assert.Equal("done:hello", result.Require<ChangeAnswer>().Data.Text);
        var note = result.Context.Latest<ChangeNote>();
        Assert.NotNull(note);
        Assert.Equal("HELLO", note!.Data.Text);
        var seedArtifact = result.Context.Latest<ChangeSeed>()!;
        Assert.Contains(result.Context.Relations(sourceId: note.Id),
            relation => relation.RelationName == Relations.DerivedFrom &&
                        relation.TargetId == seedArtifact.Id);
    }
}
