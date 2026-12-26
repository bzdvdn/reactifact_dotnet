using Reactifact;

namespace Reactifact.Tests;

public class PersistenceTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Doc(string Locator, string Text);
    private sealed record Question(string Text);
    private sealed record Delivery(string Text);

    [Fact]
    public void Context_Json_Roundtrip_Preserves_State_Hash_History_Relations_And_Events()
    {
        var context = new Context();
        context.Create(new Seed("hello"), "seed");
        context.Create(new Doc("policy.md", "text"), "doc");
        var patch1 = new Patch { Author = "answer" };
        patch1.Create(new Answer("v1"), "answer:1");
        patch1.Link("answer:1", Relations.DerivedFrom, "seed");
        patch1.Link("answer:1", Relations.SupportedBy, "doc");
        var commit1 = context.ApplyPatch(patch1)!;
        context.DrainEvents();
        var patch2 = new Patch { Author = "answer" };
        patch2.Update("answer:1", new Answer("v2"));
        var commit2 = context.ApplyPatch(patch2)!;
        var patch3 = new Patch { Author = "cleanup" };
        patch3.Delete("doc");
        var commit3 = context.ApplyPatch(patch3)!;
        var expectedHash = ContextHashing.ContextHash(context);
        var expectedEvents = context.PendingEvents.ToArray();
        var json = ContextSerializer.ToJson(context);

        var restored = ContextSerializer.FromJson(json);

        Assert.Equal(expectedHash, ContextHashing.ContextHash(restored));
        Assert.Equal(context.Version, restored.Version);
        Assert.Equal(context.HeadId, restored.HeadId);
        Assert.Equal(context.Commits.Select(c => c.Id).ToArray(), restored.Commits.Select(c => c.Id).ToArray());
        Assert.Equal(expectedEvents, restored.PendingEvents.ToArray());
        Assert.Equal(context.ListAll().Select(a => a.Id).ToArray(), restored.ListAll().Select(a => a.Id).ToArray());
        Assert.Equal("v2", restored.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(2, restored.Require<Answer>("answer:1").Version);

        var history = restored.VersionHistory("answer:1");
        Assert.Equal(2, history.Count);
        Assert.Equal(commit1.Id, history[0].CommitId);
        Assert.Equal(commit2.Id, history[1].CommitId);
        Assert.Equal("v1", Assert.IsType<Answer>(history[0].Data).Text);
        Assert.All(restored.VersionHistory("seed"), version => Assert.Null(version.CommitId));
        Assert.All(restored.VersionHistory("doc"), version => Assert.Null(version.CommitId));

        var deletedDoc = restored.LastDeleted("doc");
        Assert.NotNull(deletedDoc);
        Assert.Equal("policy.md", Assert.IsType<Doc>(deletedDoc!.Data).Locator);
        Assert.Equal(context.Relations().OrderBy(r => r.TargetId, StringComparer.Ordinal).ToArray(),
            restored.Relations().OrderBy(r => r.TargetId, StringComparer.Ordinal).ToArray());
        Assert.Equal(commit3.Id, restored.Commits[^1].Id);
    }

    [Fact]
    public async Task Restored_Seed_Context_Continues_With_Same_Result_And_Hash()
    {
        var flow = new Flow("persist-flow");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text + "!"),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();

        var originalSeed = new Context();
        originalSeed.Create(new Seed("go"), "seed");
        var json = ContextSerializer.ToJson(originalSeed);
        var restoredSeed = ContextSerializer.FromJson(json);
        Assert.Single(restoredSeed.PendingEvents);

        var originalRun = await app.RunAsync(originalSeed);
        var restoredRun = await app.RunAsync(restoredSeed);

        Assert.Equal(originalRun.Hash, restoredRun.Hash);
        Assert.Equal("go!", originalRun.Require<Answer>().Data.Text);
        Assert.Equal(originalRun.Require<Answer>().Data.Text, restoredRun.Require<Answer>().Data.Text);
    }

    [Fact]
    public async Task Pending_Question_Survives_Roundtrip_And_Resumes_After_Restore()
    {
        var flow = new Flow("persist-hitl");
        var question = flow.Input<Question>();
        var approve = flow.Node<Answer>(
            "approve",
            ctx => NodeOutput.Human<Answer>("Deploy?", kind: QuestionKind.Approval),
            Inputs.Of(("question", question)));
        var deliver = flow.Node<Delivery>(
            "deliver",
            ctx => new Delivery(ctx.Value<Answer>("answer").Text),
            Inputs.Of(("answer", approve)));
        flow.Output(deliver);
        var app = flow.BuildApplication();

        var context = new Context();
        context.Create(new Question("ship?"), "question");
        await app.RunAsync(context);
        var pending = Assert.Single(context.List<PendingQuestion>());
        var json = ContextSerializer.ToJson(context);

        var restored = ContextSerializer.FromJson(json);
        Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));
        var restoredPending = Assert.Single(restored.List<PendingQuestion>());
        Assert.Equal(pending.Id, restoredPending.Id);
        Assert.Equal(QuestionStatus.Pending, restoredPending.Data.Status);

        restored.ResolveQuestion(restoredPending.Id, new Answer("yes"));
        var resumed = await app.RunAsync(restored);

        Assert.Equal("yes", resumed.Require<Delivery>().Data.Text);
        Assert.Equal(QuestionStatus.Answered, restored.Require<PendingQuestion>(restoredPending.Id).Data.Status);
    }

    [Fact]
    public void Unknown_Type_Is_Rejected_With_Actionable_Error()
    {
        var context = new Context();
        context.Create(new Seed("hello"), "seed");
        var json = ContextSerializer.ToJson(context);
        var typeId = ArtifactTypes.IdOf(typeof(Seed));
        var tampered = json.Replace(typeId, "Missing.Type", StringComparison.Ordinal);
        Assert.NotEqual(json, tampered);

        var exception = Assert.Throws<ContextSerializationException>(() => ContextSerializer.FromJson(tampered));

        Assert.Contains("unknown artifact type 'Missing.Type'", exception.Message);
        Assert.Contains("ArtifactTypes.Register", exception.Message);
    }

    [Fact]
    public void Tampered_Payload_Is_Rejected_By_Content_Hash()
    {
        var context = new Context();
        context.Create(new Seed("unique-payload-value"), "seed");
        var json = ContextSerializer.ToJson(context);
        var tampered = json.Replace("unique-payload-value", "tampered-payload-value", StringComparison.Ordinal);
        Assert.NotEqual(json, tampered);

        var exception = Assert.Throws<ContextSerializationException>(() => ContextSerializer.FromJson(tampered));

        Assert.Contains("content hash mismatch", exception.Message);
    }

    [Fact]
    public void Invalid_Json_Is_Wrapped_In_ContextSerializationException()
    {
        var exception = Assert.Throws<ContextSerializationException>(() => ContextSerializer.FromJson("{not-json"));
        Assert.Contains("invalid context JSON", exception.Message);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public void SaveFile_And_LoadFile_Roundtrip_Context()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-context-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "nested", "context.json");
        try
        {
            var context = new Context();
            context.Create(new Seed("file"), "seed");
            context.ApplyPatch(new Patch().Create(new Answer("ok"), "answer:1"));

            ContextSerializer.SaveFile(context, path);
            var restored = ContextSerializer.LoadFile(path);

            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));
            Assert.Equal("ok", restored.Require<Answer>("answer:1").Data.Text);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void At_Version_Rewinds_Artifacts_Relations_And_Hash()
    {
        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var hash0 = ContextHashing.ContextHash(context);

        var patch1 = new Patch { Author = "n1" };
        patch1.Create(new Answer("one"), "answer:1");
        patch1.Link("answer:1", Relations.DerivedFrom, "seed");
        var commit1 = context.ApplyPatch(patch1)!;
        var hash1 = ContextHashing.ContextHash(context);

        var patch2 = new Patch { Author = "n2" };
        patch2.Update("answer:1", new Answer("two"));
        patch2.Link("answer:1", Relations.SupportedBy, "seed");
        var commit2 = context.ApplyPatch(patch2)!;
        var hash2 = ContextHashing.ContextHash(context);

        var patch3 = new Patch { Author = "n3" };
        patch3.Delete("answer:1");
        context.ApplyPatch(patch3);
        var hash3 = ContextHashing.ContextHash(context);

        var at0 = context.At(0);
        Assert.Equal(0, at0.Version);
        Assert.Null(at0.Get("answer:1"));
        Assert.Equal(hash0, ContextHashing.ContextHash(at0));
        Assert.Empty(at0.Relations());

        var at1 = context.At(1);
        Assert.Equal(1, at1.Version);
        Assert.Equal("one", at1.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(1, at1.Require<Answer>("answer:1").Version);
        Assert.Equal(hash1, ContextHashing.ContextHash(at1));
        Assert.Equal(commit1.Id, Assert.Single(at1.Commits).Id);
        Assert.Single(at1.Relations());
        Assert.Empty(at1.PendingEvents);

        var at2 = context.At(2);
        Assert.Equal(2, at2.Version);
        Assert.Equal("two", at2.Require<Answer>("answer:1").Data.Text);
        Assert.Equal(hash2, ContextHashing.ContextHash(at2));
        Assert.Equal(2, at2.Relations().Count);
        Assert.Equal(commit2.Id, at2.Commits[^1].Id);

        var at3 = context.At(3);
        Assert.Equal(3, at3.Version);
        Assert.Null(at3.Get("answer:1"));
        Assert.NotNull(at3.LastDeleted("answer:1"));
        Assert.Equal(hash3, ContextHashing.ContextHash(at3));

        Assert.Throws<ArgumentOutOfRangeException>(() => context.At(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => context.At(-1));
    }

    [Fact]
    public void Commit_Version_Attribution_Is_Per_Commit_Not_Overwritten()
    {
        var context = new Context();
        var seed = context.Create(new Seed("go"), "seed");
        var first = context.ApplyPatch(new Patch().Create(new Answer("one"), "answer:1"))!;
        var second = context.ApplyPatch(new Patch().Update(seed.Id, new Seed("changed")))!;

        Assert.Equal(first.Id, context.VersionHistory("answer:1").Single().CommitId);
        Assert.Equal(second.Id, context.VersionHistory("seed")[^1].CommitId);
        Assert.Null(context.VersionHistory("seed")[0].CommitId);
        Assert.Equal(second.Id, context.Commits[^1].Id);
    }

    [Fact]
    public void BuiltInRuntimeTypes_Are_Registered_For_Deserialization()
    {
        Assert.True(ArtifactTypes.TryResolve("Reactifact.PendingQuestion", out var questionType));
        Assert.Equal(typeof(PendingQuestion), questionType);
        Assert.True(ArtifactTypes.TryResolve("Reactifact.PendingAction", out var actionType));
        Assert.Equal(typeof(PendingAction), actionType);
        Assert.True(ArtifactTypes.TryResolve("reactifact.deletion", out var deletionType));
        Assert.Equal(typeof(Deletion), deletionType);
    }

    [Fact]
    public void InMemorySessionStore_Roundtrips_And_Isolates_Snapshots()
    {
        var store = new InMemorySessionStore();
        var context = new Context();
        context.Create(new Seed("one"), "seed");

        store.Save("s1", context);
        context.Update("seed", new Seed("two"));

        var loaded = store.Load("s1");
        Assert.NotNull(loaded);
        Assert.Equal("one", loaded!.Require<Seed>("seed").Data.Text);
        Assert.Null(store.Load("missing"));
        Assert.Equal(["s1"], store.List().ToArray());
        Assert.True(store.Delete("s1"));
        Assert.False(store.Delete("s1"));
        Assert.Empty(store.List());
    }

    [Fact]
    public void Context_CompactHistory_Bounds_Commits_And_Versions_And_RoundTrips()
    {
        var context = new Context();
        context.Create(new Seed("seed"), "seed");
        context.ApplyPatch(new Patch().Create(new Answer("v1"), "answer"));
        for (var i = 2; i <= 6; i++)
        {
            context.ApplyPatch(new Patch().Update("answer", new Answer($"v{i}")));
        }
        Assert.Equal(6, context.Version);
        Assert.Equal(6, context.VersionHistory("answer").Count);

        context.CompactHistory(keepCommits: 2, keepVersionsPerArtifact: 1);

        Assert.Equal(4, context.BaseVersion);
        Assert.Equal(2, context.Commits.Count);
        Assert.Equal(6, context.Version);
        Assert.Single(context.VersionHistory("answer"));
        Assert.Equal("v6", context.Require<Answer>("answer").Data.Text);
        Assert.Throws<ArgumentOutOfRangeException>(() => context.At(3));
        Assert.Throws<InvalidOperationException>(() => context.At(5));

        var restored = ContextSerializer.FromJson(ContextSerializer.ToJson(context));
        Assert.Equal(4, restored.BaseVersion);
        Assert.Equal(2, restored.Commits.Count);
        Assert.Equal(6, restored.Version);
        Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(restored));

        restored.ApplyPatch(new Patch().Update("answer", new Answer("v7")));
        Assert.Equal(7, restored.Version);
        Assert.Equal(3, restored.Commits.Count);
        Assert.Equal(4, restored.BaseVersion);
        Assert.Equal("v7", restored.Require<Answer>("answer").Data.Text);
    }

    [Fact]
    public void FileSessionStore_Persists_Sessions_Across_Instances_And_Sanitizes_Ids()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-sessions", Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSessionStore(directory);
            var context = new Context();
            context.Create(new Seed("file"), "seed");
            var sessionId = "user/42: сессия";
            store.Save(sessionId, context);
            store.Save("second", context);

            Assert.Equal(["second", sessionId], store.List().ToArray());
            Assert.Equal(2, Directory.EnumerateFiles(directory, "*.json").Count());
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
            Assert.DoesNotContain(Path.DirectorySeparatorChar, Path.GetFileName(store.List()[0]));

            var reopened = new FileSessionStore(directory);
            var loaded = reopened.Load(sessionId);
            Assert.NotNull(loaded);
            Assert.Equal(ContextHashing.ContextHash(context), ContextHashing.ContextHash(loaded!));
            Assert.Equal("file", loaded.Require<Seed>("seed").Data.Text);
            Assert.Equal(2, reopened.List().Count);
            Assert.True(reopened.Delete(sessionId));
            Assert.False(reopened.Delete(sessionId));
            Assert.Null(reopened.Load(sessionId));
            Assert.Equal(["second"], reopened.List().ToArray());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Replay_Verifies_Deterministic_Run_And_Detects_Expected_Hash_Mismatch()
    {
        var flow = new Flow("replay");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text + "!"),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();

        Context SeedContext()
        {
            var context = new Context();
            context.Create(new Seed("go"), "seed");
            return context;
        }

        var first = await app.RunAsync(SeedContext());
        var report = await Replay.VerifyAsync(app, SeedContext(), first.Hash);

        Assert.True(report.Verified);
        Assert.Equal(first.Hash, report.ActualHash);
        Assert.Equal(first.Hash, report.ReplayedHash);
        Assert.Equal(first.Hash, report.ExpectedHash);
        Assert.Equal(first.Outcome, report.FirstOutcome);
        Assert.Equal(first.Outcome, report.ReplayOutcome);
        Assert.Equal(first.Runs, report.Runs);

        var mismatch = await Replay.VerifyAsync(app, SeedContext(), "deadbeef");
        Assert.False(mismatch.Verified);
        Assert.Equal(first.Hash, mismatch.ActualHash);
        Assert.Equal(first.Hash, mismatch.ReplayedHash);
        Assert.Equal("deadbeef", mismatch.ExpectedHash);
    }

    [Fact]
    public async Task Replay_Detects_Nondeterministic_Node_Output()
    {
        var flow = new Flow("nondeterministic");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(Guid.NewGuid().ToString("N")),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();
        var context = new Context();
        context.Create(new Seed("go"), "seed");

        var report = await Replay.VerifyAsync(app, context);

        Assert.False(report.Verified);
        Assert.NotEqual(report.ActualHash, report.ReplayedHash);
        Assert.Equal(RunOutcome.Completed, report.FirstOutcome);
        Assert.Equal(RunOutcome.Completed, report.ReplayOutcome);
    }
}
