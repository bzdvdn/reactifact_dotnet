using Reactifact;

namespace Reactifact.Tests;

public class ContextTransactionTests
{
    private sealed record Note(string Text);
    private sealed record Other(string Text);

    [Fact]
    public void ApplyPatch_Preserves_Order_And_Versions_Of_Untouched_Artifacts()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        context.Create(new Note("c"), "c");
        context.DrainEvents();

        var versionB = context.Get("b")!.Version;
        var patch = new Patch().Update("a", new Note("a2"));
        Assert.NotNull(context.ApplyPatch(patch));

        Assert.Equal(["a", "b", "c"], context.ListAll().Select(artifact => artifact.Id).ToArray());
        Assert.Equal(2, context.Get("a")!.Version);
        Assert.Equal(versionB, context.Get("b")!.Version);
        Assert.Equal("b", context.Get<Note>("b")!.Data.Text);
        Assert.Equal(1, context.Version);
    }

    [Fact]
    public void ApplyPatch_Failure_After_Link_And_Update_Rolls_Back_Everything()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        context.DrainEvents();

        var patch = new Patch { Author = "broken" };
        patch.Link("a", Relations.DerivedFrom, "b");
        patch.Update("missing", new Note("boom"));

        Assert.Throws<KeyNotFoundException>(() => context.ApplyPatch(patch));

        Assert.Empty(context.Relations());
        Assert.Equal(0, context.Version);
        Assert.Empty(context.Commits);
        Assert.Empty(context.PendingEvents);
        Assert.Equal("b", context.Get<Note>("b")!.Data.Text);
    }

    [Fact]
    public void Patch_Link_Unlink_Relink_In_Single_Patch_Ends_Consistent()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        context.DrainEvents();

        var patch = new Patch();
        patch.Link("a", Relations.DerivedFrom, "b");
        patch.Unlink("a", Relations.DerivedFrom);
        patch.Link("a", Relations.DerivedFrom, "b");

        var commit = context.ApplyPatch(patch);

        Assert.NotNull(commit);
        Assert.Equal(["link", "unlink", "link"], commit!.Operations.Select(operation => operation.Kind).ToArray());
        var edge = Assert.Single(context.Relations());
        Assert.Equal(new Relation("a", Relations.DerivedFrom, "b"), edge);
    }

    [Fact]
    public void Patch_Delete_And_Recreate_Same_Id_Resets_State_And_Appends_Order()
    {
        var context = new Context();
        context.Create(new Other("keep"), "keep");
        context.Create(new Note("old"), "note");
        context.DrainEvents();

        var patch = new Patch();
        patch.Delete("note");
        patch.Create(new Note("new"), "note");
        var commit = context.ApplyPatch(patch);

        Assert.NotNull(commit);
        Assert.Equal(["keep", "note"], context.ListAll().Select(artifact => artifact.Id).ToArray());
        Assert.Equal("new", context.Get<Note>("note")!.Data.Text);
        Assert.Equal(1, context.Get("note")!.Version);
        Assert.Null(context.LastDeleted("note"));
        Assert.Equal("new", context.VersionHistory("note")[^1].Data is Note note ? note.Text : null);
    }

    [Fact]
    public void Stale_Events_Are_Emitted_For_Read_Tracked_Commits()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        context.DrainEvents();

        var readPatch = new Patch { Author = "reader" };
        readPatch.Reads.Add("a");
        readPatch.Update("b", new Note("b2"));
        context.ApplyPatch(readPatch);
        context.DrainEvents();

        var update = new Patch { Author = "writer" };
        update.Update("a", new Note("a2"));
        context.ApplyPatch(update);

        var stale = context.PendingEvents.Where(evt => evt.Type == EventType.ArtifactStale).ToArray();
        var evt = Assert.Single(stale);
        Assert.Equal("b", evt.ArtifactId);
    }

    [Fact]
    public void Branch_And_Checkpoints_Remain_Isolated_After_Incremental_State_Changes()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.ApplyPatch(new Patch().Update("a", new Note("a2")));
        var branch = context.Branch();

        context.ApplyPatch(new Patch().Update("a", new Note("a3")));
        branch.ApplyPatch(new Patch().Update("a", new Note("branch")));

        Assert.Equal("a3", context.Get<Note>("a")!.Data.Text);
        Assert.Equal("branch", branch.Get<Note>("a")!.Data.Text);
        Assert.Equal("a2", context.At(1).Get<Note>("a")!.Data.Text);
        Assert.Single(context.ListAll());
    }

    [Fact]
    public async Task Concurrent_Runs_On_Same_Context_Are_Rejected()
    {
        var flow = new Flow("slow");
        var input = flow.Input<Note>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var node = flow.Node<Note>(
            "slow",
            async ctx =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ctx.CancellationToken);
                return new Note(ctx.Value<Note>(input).Text + "!");
            },
            Inputs.Of(("note", input)));
        flow.Output(node);
        var app = flow.BuildApplication();
        var context = new Context();
        context.Create(new Note("hi"), "note");

        var first = app.RunAsync(context);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunAsync(context));
            Assert.Contains("already being executed", error.Message);
        }
        finally
        {
            release.SetResult();
        }
        await first.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
