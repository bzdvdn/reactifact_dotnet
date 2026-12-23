using Reactifact;

namespace Reactifact.Tests;

public class CheckpointTests
{
    private sealed record Note(string Text);

    private static Context BuildContext()
    {
        var context = new Context();
        context.Create(new Note("seed"), "note:seed");
        context.ApplyPatch(new Patch().Create(new Note("one"), "note:1"));
        context.ApplyPatch(new Patch().Update("note:1", new Note("two")));
        return context;
    }

    [Fact]
    public void Context_Checkpoints_Resolve_And_At_Restores_Commit_State()
    {
        var context = BuildContext();
        var checkpoints = context.Checkpoints();

        Assert.Equal(2, checkpoints.Count);
        Assert.Equal(1, checkpoints[0].Version);
        Assert.Equal(2, checkpoints[1].Version);
        Assert.Equal(checkpoints[1].Id, context.Commits[^1].Id);
        Assert.Equal(context.Checkpoint(checkpoints[0].Id)!, checkpoints[0]);
        Assert.Equal(checkpoints[1], context.Checkpoint(2));
        Assert.Null(context.Checkpoint("missing"));
        Assert.Null(context.Checkpoint(99));

        var first = context.At(checkpoints[0]);
        Assert.Equal("one", first.Require<Note>("note:1").Data.Text);
        Assert.Equal(1, first.Version);
        Assert.Equal("two", context.Require<Note>("note:1").Data.Text);
        var byId = context.At(checkpoints[1].Id);
        Assert.Equal("two", byId.Require<Note>("note:1").Data.Text);
    }

    [Fact]
    public void SessionStore_Extensions_Expose_Checkpoints_LoadAt_And_Fork()
    {
        var store = new InMemorySessionStore();
        var context = BuildContext();
        store.Save("source", context);
        var checkpoints = store.Checkpoints("source");
        Assert.Equal(2, checkpoints.Count);
        Assert.Equal("one", store.LoadAt("source", 1)!.Require<Note>("note:1").Data.Text);
        Assert.Equal("one", store.LoadAt("source", checkpoints[0])!.Require<Note>("note:1").Data.Text);

        var forked = store.Fork("source", "fork", atVersion: 1);
        Assert.Equal("one", forked.Require<Note>("note:1").Data.Text);
        Assert.Equal("one", store.Load("fork")!.Require<Note>("note:1").Data.Text);
        Assert.Equal("two", store.Load("source")!.Require<Note>("note:1").Data.Text);
        var error = Assert.Throws<InvalidOperationException>(() => store.Fork("source", "fork"));
        Assert.Contains("already exists", error.Message);
        store.Fork("source", "fork", atCheckpoint: checkpoints[1], overwrite: true);
        Assert.Equal("two", store.Load("fork")!.Require<Note>("note:1").Data.Text);

        Assert.Throws<KeyNotFoundException>(() => store.Checkpoints("missing"));
        Assert.Throws<KeyNotFoundException>(() => store.Fork("missing", "new"));
    }
}
