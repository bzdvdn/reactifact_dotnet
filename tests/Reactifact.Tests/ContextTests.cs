using System.Globalization;
using Reactifact;

namespace Reactifact.Tests;

public class ContextTests
{
    private sealed record Note(string Text, int Count = 0);
    private sealed record Other(string Value);
    private sealed record SourceDoc(string Locator, string Text);
    private sealed record Digest(string Text);

    [Fact]
    public void Create_Is_Idempotent_For_Existing_Id()
    {
        var context = new Context();
        var first = context.Create(new Note("hello"), "note:1");
        var eventsAfterFirst = context.PendingEvents.Count;

        var second = context.Create(new Note("different"), "note:1");

        Assert.Same(first, second);
        Assert.Equal("hello", second.Data.Text);
        Assert.Equal(eventsAfterFirst, context.PendingEvents.Count);
        Assert.Single(context.List<Note>());
    }

    [Fact]
    public void Update_Bumps_Version_And_Emits_Event_Only_When_Changed()
    {
        var context = new Context();
        var note = context.Create(new Note("v1"), "note:1");
        context.DrainEvents();

        var bumped = context.Update(note, new Note("v2"));
        Assert.Equal(2, bumped.Version);
        Assert.Single(context.PendingEvents);
        Assert.Equal(EventType.ArtifactUpdated, context.PendingEvents[0].Type);
        Assert.Equal("v2", context.Latest<Note>()!.Data.Text);

        var noOp = context.Update(bumped, new Note("v2"));
        Assert.Same(bumped, noOp);
        Assert.Single(context.PendingEvents);
    }

    [Fact]
    public void Update_With_Wrong_Expected_Version_Throws_Conflict()
    {
        var context = new Context();
        var note = context.Create(new Note("v1"), "note:1");
        context.Update(note, new Note("v2"));

        var error = Assert.Throws<ArtifactConflict>(() =>
            context.Update("note:1", new Note("v3"), expectedVersion: 1));
        Assert.Equal("note:1", error.ArtifactId);
        Assert.Equal(1, error.Expected);
        Assert.Equal(2, error.Actual);
        Assert.Equal("v2", context.Get<Note>("note:1")!.Data.Text);
    }

    [Fact]
    public void Delete_Removes_Active_Artifact_But_Keeps_Snapshot_And_Event()
    {
        var context = new Context();
        context.Create(new Note("v1"), "note:1");
        context.DrainEvents();

        Assert.True(context.Delete("note:1"));
        Assert.False(context.Delete("note:1"));
        Assert.Null(context.Get("note:1"));
        Assert.Equal("v1", context.LastDeleted("note:1")!.Data is Note n ? n.Text : null);
        var evt = Assert.Single(context.PendingEvents);
        Assert.Equal(EventType.ArtifactDeleted, evt.Type);
        Assert.Equal("note:1", evt.ArtifactId);
        Assert.Single(context.VersionHistory("note:1"));
    }

    [Fact]
    public void ApplyPatch_Is_Atomic_And_Leaves_No_Partial_State()
    {
        var context = new Context();
        var patch = new Patch { Author = "test" };
        patch.Create(new Note("ok"), "note:1");
        patch.Update("missing", new Note("boom"));

        Assert.Throws<KeyNotFoundException>(() => context.ApplyPatch(patch));

        Assert.Null(context.Get("note:1"));
        Assert.Equal(0, context.Version);
        Assert.Empty(context.Commits);
        Assert.Empty(context.PendingEvents);
    }

    [Fact]
    public void ApplyPatch_Noop_Operations_Do_Not_Create_A_Commit()
    {
        var context = new Context();
        context.Create(new Note("same"), "note:1");
        context.DrainEvents();
        var version = context.Version;

        var patch = new Patch();
        patch.Create(new Note("same"), "note:1");
        patch.Update("note:1", new Note("same"));

        Assert.Null(context.ApplyPatch(patch));
        Assert.Equal(version, context.Version);
        Assert.Empty(context.PendingEvents);
        Assert.Empty(context.Commits);
    }

    [Fact]
    public void ApplyPatch_Create_With_Existing_Id_Refreshes_Into_New_Version()
    {
        var context = new Context();
        context.Create(new Note("v1"), "note:1");
        context.DrainEvents();
        var patch = new Patch { Author = "writer" };
        patch.Create(new Note("v2"), "note:1");

        var commit = context.ApplyPatch(patch);

        Assert.NotNull(commit);
        Assert.Equal("writer", commit!.Author);
        Assert.Equal(2, context.Get<Note>("note:1")!.Version);
        Assert.Equal(1, commit.Version);
        Assert.Equal(EventType.ArtifactUpdated, Assert.Single(context.PendingEvents).Type);
        Assert.Equal("refresh", commit.Operations[0].Kind);
        Assert.Equal("writer", context.Get<Note>("note:1")!.ProducedBy);
    }

    [Fact]
    public void Patch_Link_And_Unlink_Are_Commit_Operations()
    {
        var context = new Context();
        context.Create(new Note("a"), "a");
        context.Create(new Note("b"), "b");
        context.DrainEvents();

        var patch = new Patch();
        patch.Link("a", Relations.DerivedFrom, "b");
        var first = context.ApplyPatch(patch);
        Assert.NotNull(first);
        Assert.Single(context.Relations(sourceId: "a", relation: Relations.DerivedFrom));

        patch = new Patch();
        patch.Link("a", Relations.DerivedFrom, "b"); // duplicate is a no-op
        Assert.Null(context.ApplyPatch(patch));

        patch = new Patch();
        patch.Unlink("a", Relations.DerivedFrom);
        Assert.NotNull(context.ApplyPatch(patch));
        Assert.Empty(context.Relations());
    }

    [Fact]
    public void Provenance_Why_And_Sources_Walk_Relations()
    {
        var context = new Context();
        context.Create(new SourceDoc("transactions.csv", "rows"), "transactions");
        context.Create(new SourceDoc("budget.csv", "rows"), "budget");
        context.Create(new Digest("total"), "digest");
        var patch = new Patch();
        patch.Link("digest", Relations.CalculatedFrom, "transactions");
        patch.Link("digest", Relations.CalculatedFrom, "budget");
        context.ApplyPatch(patch);

        var digest = context.Get<Digest>("digest")!;
        var why = context.Why(digest);
        Assert.Equal(2, why.Count);
        Assert.All(why, link => Assert.Equal(1, link.Depth));
        Assert.Equal(["budget.csv", "transactions.csv"], context.Sources(digest).Order().ToArray());
        Assert.Empty(context.Incoming("digest"));
        Assert.Single(context.Incoming("transactions"));
        Assert.Equal(2, context.Related("digest", Relations.CalculatedFrom).Count);
    }

    [Fact]
    public void ContextHash_Is_Stable_Across_Equal_Runs_And_Ignores_Timestamps()
    {
        static Context Build()
        {
            var context = new Context();
            context.Create(new Note("hello"), "note:1");
            context.Create(new SourceDoc("policy.md", "text"), "doc");
            context.ApplyPatch(new Patch().Link("note:1", Relations.SupportedBy, "doc"));
            return context;
        }

        var first = Build();
        var second = Build();
        Assert.Equal(ContextHashing.ContextHash(first), ContextHashing.ContextHash(second));

        second.Update("note:1", new Note("changed"));
        Assert.NotEqual(ContextHashing.ContextHash(first), ContextHashing.ContextHash(second));
    }

    [Fact]
    public void ContentHash_Is_Independent_Of_Property_Order_And_Culture()
    {
        var a = Hashing.ContentHash(new { Alpha = 1.5, Beta = "x" });
        var b = Hashing.ContentHash(new { Beta = "x", Alpha = 1.5 });
        Assert.Equal(a, b);

        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var underCulture = Hashing.ContentHash(new { Alpha = 1.5, Beta = "x" });
            Assert.Equal(a, underCulture);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Clone_Is_Isolated_From_Subsequent_Writes()
    {
        var context = new Context();
        var note = context.Create(new Note("v1"), "note:1");
        var clone = context.Clone();

        context.Update(note, new Note("v2"));

        Assert.Equal("v2", context.Latest<Note>()!.Data.Text);
        Assert.Equal("v1", clone.Latest<Note>()!.Data.Text);
        Assert.NotEqual(context.PendingEvents.Count, clone.PendingEvents.Count);
    }

    [Fact]
    public void Type_Mismatch_Is_Rejected()
    {
        var context = new Context();
        context.Create(new Note("a"), "id");
        Assert.Throws<ArtifactTypeMismatch>(() => context.Create(new Other("b"), "id"));
        Assert.Throws<ArtifactTypeMismatch>(() => context.Get<Other>("id"));
    }
}
