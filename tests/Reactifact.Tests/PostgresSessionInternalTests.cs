using Reactifact;
using Reactifact.Postgres;

namespace Reactifact.Tests;

public class PostgresSessionInternalTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    [Fact]
    public void SessionDeltaMerger_Applies_Multiple_Deltas_With_Last_Write_Wins()
    {
        var context = new Context();
        context.Create(new Seed("base"), "seed");
        context.ApplyPatch(new Patch().Create(new Answer("v0"), "answer:1"));
        var baseJson = ContextSerializer.ToJson(context);
        var previous = ContextSerializer.ToSnapshot(context);
        var deltas = new List<SessionDelta>();
        for (var i = 1; i <= 5; i++)
        {
            context.ApplyPatch(new Patch().Update("answer:1", new Answer($"v{i}")));
            var current = ContextSerializer.ToSnapshot(context);
            deltas.Add(SessionDelta.FromSnapshots(previous, current));
            previous = current;
        }

        var merged = SessionDeltaMerger.Merge(baseJson, deltas);
        var restored = ContextSerializer.FromSnapshot(merged);

        Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));
        Assert.Equal("v5", restored.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(6, restored.Require<Answer>("answer:1").Version);
        Assert.Equal(6, restored.Checkpoints().Count);
        Assert.Equal(6, restored.Version);
    }

    [Fact]
    public void SessionDeltaMerger_Handles_Delete_Recreate_And_Duplicate_Commit_Entries()
    {
        var context = new Context();
        context.Create(new Seed("base"), "seed");
        context.ApplyPatch(new Patch().Create(new Answer("a"), "answer:1"));
        var baseJson = ContextSerializer.ToJson(context);
        var previous = ContextSerializer.ToSnapshot(context);
        var deltas = new List<SessionDelta>();

        context.ApplyPatch(new Patch().Delete("answer:1"));
        var afterDelete = ContextSerializer.ToSnapshot(context);
        deltas.Add(SessionDelta.FromSnapshots(previous, afterDelete));
        previous = afterDelete;

        context.ApplyPatch(new Patch().Create(new Answer("b"), "answer:1"));
        var afterRecreate = ContextSerializer.ToSnapshot(context);
        var recreate = SessionDelta.FromSnapshots(previous, afterRecreate);
        deltas.Add(recreate);
        deltas.Add(recreate); // duplicate log entry must not duplicate commits or versions

        var merged = SessionDeltaMerger.Merge(baseJson, deltas);
        var restored = ContextSerializer.FromSnapshot(merged);

        Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));
        Assert.Equal("b", restored.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(1, restored.Require<Answer>("answer:1").Version);
        Assert.Equal(3, restored.Commits.Count);
    }

    [Fact]
    public void SessionDeltaMerger_Handles_Large_Base_And_Many_Small_Deltas()
    {
        var context = new Context();
        for (var i = 0; i < 1_000; i++)
        {
            context.Create(new Seed($"seed-{i}"), $"seed:{i}");
        }
        context.ApplyPatch(new Patch().Create(new Answer("0"), "answer:1"));
        var baseJson = ContextSerializer.ToJson(context);
        var previous = ContextSerializer.ToSnapshot(context);
        var deltas = new List<SessionDelta>();
        for (var i = 1; i <= 100; i++)
        {
            context.ApplyPatch(new Patch().Update("answer:1", new Answer(i.ToString())));
            var current = ContextSerializer.ToSnapshot(context);
            deltas.Add(SessionDelta.FromSnapshots(previous, current));
            previous = current;
        }

        var merged = SessionDeltaMerger.Merge(baseJson, deltas);
        var restored = ContextSerializer.FromSnapshot(merged);

        Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));
        Assert.Equal("100", restored.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(1_001, restored.ListAll().Count);
    }
}
