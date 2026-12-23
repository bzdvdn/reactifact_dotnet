using System.Text.Json;
using Reactifact;

namespace Reactifact.Tests;

public class KindsAndScopeTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record ScopeTrigger(string QueryIdLower, string Text);
    private sealed record ScopeEntry(string QueryId, string Text);
    private sealed record KeyTrigger(string Group, string Text);
    private sealed record KeyEntry(string Group, string Text);
    private sealed record OwnerQuestion(string Group, string Text);
    private sealed record OwnerMemory(string QueryId, string Text);

    [Fact]
    public void RelationName_Exposes_All_Kinds_And_Accepts_Raw_Strings()
    {
        Assert.Equal(8, Relations.All.Count);
        Assert.Equal(8, RelationName.All.Count);
        Assert.Equal(Relations.DefaultRelations, Relations.All);
        Assert.Equal(Relations.DerivedFrom, RelationName.DerivedFrom.Value);
        Assert.Equal("resolved_from", RelationName.ResolvedFrom.Value);
        Assert.Equal("refuted_by", RelationName.RefutedBy.Value);
        Assert.Equal("contradicted_by", RelationName.ContradictedBy.Value);
        Assert.True(RelationName.DerivedFrom == "derived_from");
        Assert.True("derived_from" == RelationName.DerivedFrom);
        Assert.False(RelationName.DerivedFrom != "derived_from");
        Assert.Equal("custom_rel", ((string)RelationName.Parse("custom_rel")));
        Assert.True(RelationName.TryParse("supported_by", out var parsed));
        Assert.Equal(RelationName.SupportedBy, parsed);
        Assert.False(RelationName.TryParse("", out _));

        var json = JsonSerializer.Serialize(RelationName.RefutedBy, JsonDefaults.Options);
        Assert.Equal("\"refuted_by\"", json);
        Assert.Equal(RelationName.RefutedBy,
            JsonSerializer.Deserialize<RelationName>(json, JsonDefaults.Options));
    }

    [Fact]
    public void RelationName_Works_In_Patch_And_Flow_Provenance()
    {
        var context = new Context();
        context.Create(new Seed("a"), "a");
        context.Create(new Seed("b"), "b");
        var patch = new Patch();
        patch.Link("a", RelationName.ResolvedFrom, "b");
        patch.Link("a", RelationName.Parse("custom_rel"), "b");
        context.ApplyPatch(patch);
        Assert.Contains(context.Relations("a"), relation => relation.RelationName == RelationName.ResolvedFrom);
        Assert.Contains(context.Relations("a"), relation => relation.RelationName == "custom_rel");

        var flow = new Flow("typed-provenance");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text),
            Inputs.Of(("seed", seed)),
            provenance: RelationName.MaterializedFrom);
        flow.Output(answer);
        var result = flow.BuildApplication().Run(new Seed("x"));
        var produced = result.Require<Answer>();
        var target = result.Context.List<Seed>().Single();
        Assert.Contains(result.Context.Relations(sourceId: produced.Id),
            relation => relation.RelationName == RelationName.MaterializedFrom && relation.TargetId == target.Id);
    }

    [Fact]
    public async Task QuestionKind_And_Statuses_Are_Typed_Strings_With_Custom_Values()
    {
        Assert.Equal("general", ((string)QuestionKind.General).ToString());
        Assert.Equal("approval", ((string)QuestionKind.Approval).ToString());
        Assert.Equal("approve", ((string)QuestionKind.Approve).ToString());
        Assert.Equal("clarify", ((string)QuestionKind.Clarify).ToString());
        Assert.True(QuestionKind.Approval == "approval");
        Assert.True(QuestionStatus.Pending == "pending");
        Assert.True(ActionStatus.Dispatched == "dispatched");
        Assert.Equal("\"approval\"", JsonSerializer.Serialize(QuestionKind.Approval, JsonDefaults.Options));
        Assert.Equal(QuestionKind.Approval,
            JsonSerializer.Deserialize<QuestionKind>("\"approval\"", JsonDefaults.Options));
        Assert.Equal("\"pending\"", JsonSerializer.Serialize(QuestionStatus.Pending, JsonDefaults.Options));

        var custom = new PendingQuestion { Kind = "refund", Status = QuestionStatus.Pending };
        Assert.Equal("refund", custom.Kind.Value);

        var flow = new Flow("qkind");
        var seed = flow.Input<Seed>();
        var ask = flow.Node<Answer>(
            "ask",
            ctx => NodeOutput.Human<Answer>("Approve?", QuestionKind.Approval),
            Inputs.Of(("seed", seed)));
        flow.Output(ask);
        var result = await flow.BuildApplication().RunAsync(new Seed("go"));
        var pending = Assert.Single(result.Context.List<PendingQuestion>());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Equal(QuestionStatus.Pending, pending.Data.Status);
        result.Context.ResolveQuestion(pending.Id, new Answer("yes"));
        Assert.Equal(QuestionStatus.Resolved, result.Context.Require<PendingQuestion>(pending.Id).Data.Status);
    }

    [Fact]
    public async Task Scope_Field_Supports_Aliases()
    {
        var flow = new Flow("aliases");
        var trigger = flow.Input<ScopeTrigger>();
        var entries = flow.Input<ScopeEntry>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<ScopeEntry>("entry").Text),
            Inputs.Of(("trigger", trigger), ("entry", entries.Readonly())),
            scope: Scope.ByField("QueryId", aliases: ["QueryIdLower"]));
        flow.Output(answer);
        Assert.Equal("QueryId", flow.Wiring().Nodes.Single().Scope);
        var context = new Context();
        context.Create(new ScopeEntry("q1", "first"), "e1");
        context.Create(new ScopeEntry("q1", "second"), "e2");
        context.Create(new ScopeEntry("q2", "other"), "e3");
        context.Create(new ScopeTrigger("q1", "go"), "trigger");

        var result = await flow.BuildApplication().RunAsync(context);

        Assert.Equal("second", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Scope_Key_Selector_Correlates_Arbitrary_Payloads()
    {
        var scope = Scope.ByKey(data => data switch
        {
            KeyTrigger trigger => trigger.Group,
            KeyEntry entry => entry.Group,
            _ => null,
        });
        var flow = new Flow("key-scope");
        var trigger = flow.Input<KeyTrigger>();
        var entries = flow.Input<KeyEntry>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<KeyEntry>("entry").Text),
            Inputs.Of(("trigger", trigger), ("entry", entries.Readonly())),
            scope: scope);
        flow.Output(answer);
        Assert.Equal("key", flow.Wiring().Nodes.Single().Scope);
        var context = new Context();
        context.Create(new KeyEntry("g1", "one"), "e1");
        context.Create(new KeyEntry("g2", "two"), "e2");
        context.Create(new KeyTrigger("g2", "go"), "trigger");

        var result = await flow.BuildApplication().RunAsync(context);

        Assert.Equal("two", result.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Scope_Owner_Uses_Trigger_Id_And_Matches_Owner_And_Field_Artifacts()
    {
        var scope = Scope.ByField("QueryId").WithOwner(typeof(OwnerQuestion));
        var flow = new Flow("owner-scope");
        var questions = flow.Input<OwnerQuestion>();
        var memories = flow.Input<OwnerMemory>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<OwnerMemory>("memory").Text),
            Inputs.Of(("question", questions), ("memory", memories.Readonly())),
            scope: scope);
        flow.Output(answer);
        var context = new Context();
        context.Create(new OwnerQuestion("g", "why?"), "question:1");
        context.Create(new OwnerMemory("question:1", "matching"), "m1");
        context.Create(new OwnerMemory("other", "ignored"), "m2");

        var result = await flow.BuildApplication().RunAsync(context);

        Assert.Equal("matching", result.Require<Answer>().Data.Text);
    }
}
