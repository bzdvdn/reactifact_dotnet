using Reactifact;

namespace Reactifact.Tests;

public class ContextTransactionTests
{
    private sealed record Note(string Text);
    private sealed record Other(string Text);
    private sealed record Big(string Text);
    private sealed record PreviewOut(string Text);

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
    public void Stale_Events_Are_Emitted_When_A_Read_Artifact_Is_Deleted()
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

        var delete = new Patch { Author = "writer" };
        delete.Delete("a");
        context.ApplyPatch(delete);

        var stale = context.PendingEvents.Where(evt => evt.Type == EventType.ArtifactStale).ToArray();
        var evt = Assert.Single(stale);
        Assert.Equal("b", evt.ArtifactId);
    }

    [Fact]
    public void Direct_Delete_Emits_Stale_Events_For_Tracked_Dependents()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        var readPatch = new Patch { Author = "reader" };
        readPatch.Reads.Add("a");
        readPatch.Update("b", new Note("b2"));
        context.ApplyPatch(readPatch);
        context.DrainEvents();

        Assert.True(context.Delete("a"));
        var evt = Assert.Single(context.PendingEvents, item => item.Type == EventType.ArtifactStale);
        Assert.Equal("b", evt.ArtifactId);
    }

    [Fact]
    public void List_Type_Cache_Stays_Consistent_Across_Mutations_And_Branches()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Other("o"), "o");
        Assert.Single(context.List<Note>());
        Assert.Single(context.List(typeof(Note)));

        context.Update("a", new Note("a2"));
        Assert.Equal("a2", Assert.Single(context.List<Note>()).Data.Text);

        var branch = context.Branch();
        context.ApplyPatch(new Patch().Delete("a").Create(new Note("c"), "c"));
        Assert.Equal("c", Assert.Single(context.List<Note>()).Data.Text);
        Assert.Equal("a2", Assert.Single(branch.List<Note>()).Data.Text);

        Assert.True(context.Delete("c"));
        Assert.Empty(context.List<Note>());
        Assert.Single(context.List<Other>());
    }

    [Fact]
    public async Task Trace_WritePreview_Is_Bounded_For_Large_Payloads()
    {
        var flow = new Flow("big-preview");
        var input = flow.Input<Big>();
        var node = flow.Node<PreviewOut>("echo", ctx => new PreviewOut(ctx.Value<Big>(input).Text),
            Inputs.Of(("big", input)));
        flow.Output(node);
        var app = flow.BuildApplication().WithTraces();

        var result = await app.RunAsync(new Big(new string('x', 100_000)));

        var span = Assert.Single(result.Trace!.Spans);
        var preview = Assert.Single(span.WriteRefs).Data!;
        Assert.True(preview.Length <= 4001, $"preview length was {preview.Length}");
        Assert.EndsWith("…", preview);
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
