using Reactifact;

namespace Reactifact.Tests;

public class JoinAmbiguityTests
{
    private sealed record Req(string OrderId);
    private sealed record Item(string OrderId, string Source = "");
    private sealed record Label(string OrderId);
    private sealed record Merged(string ItemSource, string Label);
    private sealed record Note(string Text);

    private static Flow BuildFlow(JoinDuplicatePolicy? duplicatePolicy = null)
    {
        var flow = new Flow("ambiguous");
        var req = flow.Input<Req>();
        var left = flow.Node<Item>(
            "left",
            ctx => new Item(ctx.Value<Req>("req").OrderId, "left"),
            Inputs.Of(("req", req)),
            provenance: null);
        flow.Node<Item>(
            "right",
            ctx => new Item(ctx.Value<Req>("req").OrderId, "right"),
            Inputs.Of(("req", req)),
            provenance: null);
        var label = flow.Node<Label>(
            "label",
            ctx => new Label(ctx.Value<Req>("req").OrderId),
            Inputs.Of(("req", req)),
            provenance: null);
        var (joinedItem, joinedLabel) = flow.Join<Item, Label>(
            left,
            label,
            item => item.OrderId,
            labelData => labelData.OrderId,
            debounce: true,
            onDuplicate: duplicatePolicy);
        var merged = flow.Node<Merged>(
            "merge",
            ctx => new Merged(
                ctx.Value<Item>("item").Source,
                ctx.Value<Label>("label").OrderId),
            Inputs.Of(("item", joinedItem), ("label", joinedLabel)),
            provenance: null);
        flow.Output(merged);
        return flow;
    }

    private static async Task<AmbiguousJoinError> CaptureErrorAsync(Flow flow, Context context)
    {
        var exception = await Assert.ThrowsAsync<NodeExecutionException>(() =>
            flow.BuildApplication().RunAsync(context));
        return Assert.IsType<AmbiguousJoinError>(exception.InnerException);
    }

    [Fact]
    public void Flow_Join_Rejects_Same_Artifact_Type_Twice()
    {
        var flow = new Flow("duplicate-join");
        var first = flow.Input<Item>();
        var second = flow.Input<Item>();
        var exception = Assert.Throws<ArgumentException>(() =>
            flow.Join(first, second, item => item.OrderId, item => item.OrderId));
        Assert.Contains("artifact type 'Item' more than once", exception.Message);
    }

    [Fact]
    public async Task Runtime_Ambiguous_Join_Fails_Loud_Before_Commit()
    {
        var flow = BuildFlow();
        var context = new Context();
        context.Create(new Req("o1"), "req:1");

        var error = await CaptureErrorAsync(flow, context);

        Assert.Equal("o1", error.Key);
        Assert.Equal("Item", error.ArtifactType);
        Assert.Equal(2, error.Candidates.Count);
        Assert.All(error.Candidates, candidate =>
        {
            Assert.Contains(candidate.ArtifactId, error.CandidateIds);
            Assert.Equal("Item", candidate.ArtifactType);
            Assert.Equal(1, candidate.Version);
            Assert.NotEmpty(candidate.ContentHash);
        });
        Assert.Equal("merge", error.Agent);
        Assert.Equal("artifact_created", error.EventType);
        Assert.False(string.IsNullOrEmpty(error.EventArtifactId));
        Assert.StartsWith("run:", error.RunId, StringComparison.Ordinal);
        Assert.True(error.Generation >= 2);
        Assert.Equal(context.Version, error.ContextVersion);
        Assert.Equal(Audit.ContextHash(context), error.ContextSha256);
        var payload = error.ToDictionary();
        Assert.Equal("AmbiguousJoinError", payload["error"]);
        Assert.Equal("o1", payload["key"]);
        Assert.Equal(2, ((System.Collections.ICollection)payload["candidates"]!).Count);
        Assert.Equal(error.ContextSha256, payload["contextSha256"]);
        Assert.Equal("error", payload["policy"]);
        Assert.Empty(context.List<Merged>());

        var isolatedFlow = BuildFlow();
        var isolated = await isolatedFlow.BuildApplication(new RunConfig { IsolateErrors = true })
            .RunAsync(new Req("o2"));
        Assert.Empty(isolated.Context.List<Merged>());
        Assert.True(isolated.Errors >= 1);
        Assert.Empty(isolated.Context.PendingQuestions());
    }

    [Fact]
    public async Task Explicit_Duplicate_Policies_Resolve_Join()
    {
        var flow = BuildFlow(JoinDuplicatePolicy.LatestBy(artifact => ((Item)artifact.Data).Source));
        var result = await flow.BuildApplication().RunAsync(new Req("o3"));
        var merged = Assert.Single(result.Context.List<Merged>());
        Assert.Equal("right", merged.Data.ItemSource);
        Assert.Equal("o3", merged.Data.Label);

        var selectorFlow = BuildFlow(JoinDuplicatePolicy.FromSelector((_, candidates) => candidates[0]));
        var selectorResult = await selectorFlow.BuildApplication().RunAsync(new Req("o4"));
        Assert.Equal("left", Assert.Single(selectorResult.Context.List<Merged>()).Data.ItemSource);
    }

    [Fact]
    public async Task Same_Context_Retry_With_Selector_Replays_Pending_Generation()
    {
        var flow = BuildFlow();
        var context = new Context();
        context.Create(new Req("o5"), "req:5");
        var error = await CaptureErrorAsync(flow, context);
        Assert.Equal(Audit.ContextHash(context), error.ContextSha256);

        var fixedFlow = BuildFlow(JoinDuplicatePolicy.LatestBy(artifact => ((Item)artifact.Data).Source));
        var result = await fixedFlow.BuildApplication().RunAsync(context);
        var merged = Assert.Single(result.Context.List<Merged>());
        Assert.Equal("right", merged.Data.ItemSource);
        Assert.Equal("o5", merged.Data.Label);
        Assert.Equal(2, context.List<Item>().Count);
    }

    [Fact]
    public async Task Verify_Replay_State_Reports_Candidate_Drift()
    {
        var flow = BuildFlow();
        var context = new Context();
        context.Create(new Req("o6"), "req:6");
        var error = await CaptureErrorAsync(flow, context);

        var clean = Replay.VerifyState(error, context);
        Assert.True(clean.HashMatches);
        Assert.False(clean.CandidatesChanged);
        Assert.Equal(ReplayMode.Replay, clean.Mode);
        Assert.False(clean.Accepted);

        var firstId = error.Candidates[0].ArtifactId;
        var secondId = error.Candidates[1].ArtifactId;
        context.Update(firstId, new Item("o6", "changed"));
        context.Delete(secondId);
        context.Create(new Item("o6", "extra"), "item:extra");

        var mismatch = Assert.Throws<ReplayStateMismatch>(() => Replay.VerifyState(error, context));
        var drift = mismatch.Drift;
        Assert.False(drift.HashMatches);
        Assert.Equal([firstId], drift.Changed.Select(item => item.ArtifactId).ToArray());
        Assert.Equal(1, drift.Changed[0].RecordedVersion);
        Assert.Equal(2, drift.Changed[0].CurrentVersion);
        Assert.NotEqual(drift.Changed[0].RecordedHash, drift.Changed[0].CurrentHash);
        Assert.Equal([secondId], drift.Missing.ToArray());
        Assert.Equal(["item:extra"], drift.Added.Select(item => item.ArtifactId).ToArray());
        Assert.Contains("changed=", mismatch.Message);
        Assert.Equal(ReplayMode.Drift, drift.Mode);
        Assert.False(drift.Accepted);
        var payload = mismatch.ToDictionary();
        Assert.Equal("ReplayStateMismatch", payload["error"]);
        Assert.IsType<Dictionary<string, object?>>(payload["drift"]);

        Assert.Throws<ArgumentException>(() => Replay.RecordProvenance(context, drift));
        var noReason = Assert.Throws<ArgumentException>(() =>
            Replay.VerifyState(error, context, allowDrift: true));
        Assert.Contains("non-empty reason", noReason.Message);

        var allowed = Replay.VerifyState(
            error,
            context,
            allowDrift: true,
            reason: "candidate changed by ops",
            actor: "alice");
        Assert.False(allowed.HashMatches);
        Assert.True(allowed.CandidatesChanged);
        Assert.Equal(ReplayMode.FreshAfterDrift, allowed.Mode);
        Assert.True(allowed.Accepted);
        Assert.Equal("candidate changed by ops", allowed.Reason);
        Assert.Equal("alice", allowed.Actor);
    }

    [Fact]
    public async Task Record_Replay_Provenance_Is_Idempotent_And_Appears_In_Audit()
    {
        var flow = BuildFlow();
        var context = new Context();
        context.Create(new Req("o7"), "req:7");
        var error = await CaptureErrorAsync(flow, context);
        var clean = Replay.VerifyState(error, context);
        var record = Replay.RecordProvenance(context, clean);
        Assert.Equal(ReplayMode.Replay, record.Data.Drift.Mode);
        Assert.False(record.Data.Drift.Accepted);
        Assert.Equal(record.Id, Replay.RecordProvenance(context, clean).Id);
        Assert.Single(context.List<ReplayRecord>());

        var allowedContext = new Context();
        allowedContext.Create(new Req("o8"), "req:8");
        var secondError = await CaptureErrorAsync(flow, allowedContext);
        allowedContext.Create(new Note("unrelated"), "note:1");
        Assert.Throws<ReplayStateMismatch>(() => Replay.VerifyState(secondError, allowedContext));
        var drift = Replay.VerifyState(
            secondError,
            allowedContext,
            allowDrift: true,
            reason: "unrelated note added before retry",
            actor: "ops");
        Assert.False(drift.CandidatesChanged);
        Assert.Equal(ReplayMode.FreshAfterDrift, drift.Mode);
        var replayRecord = Replay.RecordProvenance(allowedContext, drift);
        Assert.IsType<ReplayRecord>(replayRecord.Data);

        var fixedFlow = BuildFlow(JoinDuplicatePolicy.LatestBy(artifact => ((Item)artifact.Data).Source));
        var result = await fixedFlow.BuildApplication().RunAsync(allowedContext);
        var merged = Assert.Single(result.Context.List<Merged>());

        var report = Audit.BuildReport(allowedContext, merged);
        var recorded = Assert.Single(report.Replays).Drift;
        Assert.Equal(ReplayMode.FreshAfterDrift, recorded.Mode);
        Assert.True(recorded.Accepted);
        Assert.Equal("unrelated note added before retry", recorded.Reason);
        Assert.Equal("ops", recorded.Actor);
        Assert.Equal(secondError.ContextSha256, recorded.ExpectedSha256);
        var rendered = Audit.ReportToMarkdown(report);
        Assert.Contains("## Replay provenance", rendered);
        Assert.Contains("fresh_after_drift", rendered);
        Assert.Contains("unrelated note added before retry", rendered);
        Assert.Contains("| fresh_after_drift | yes |", rendered);
    }

    [Fact]
    public void Validate_Warns_On_Multiple_Producers_For_Joined_Type()
    {
        var flow = BuildFlow();
        var warning = Assert.Single(
            flow.Warnings(),
            issue => issue.Code == "join_multiple_producers");
        Assert.Equal("warning", warning.Severity);
        Assert.Equal("merge", warning.Node);
        Assert.Equal("Item", warning.Artifact);
        Assert.Contains("left", warning.Message);
        Assert.Contains("right", warning.Message);
    }
}
