using System.Text.Json;
using Reactifact;

namespace Reactifact.Tests;

public class QualityTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);
    private sealed record Marker(string Name);
    private sealed record Unregistered(string Text);
    private sealed class FrozenClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    }

    [Fact]
    public async Task NodeContext_Reads_Inputs_By_Port_Instance()
    {
        var flow = new Flow("typed-inputs");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>(
            "answer",
            ctx => new Answer(ctx.Value<Seed>(seed).Text + ":" + ctx.Get<Seed>(seed).Id),
            Inputs.Of(("seed", seed)));
        flow.Output(answer);

        var result = await flow.BuildApplication().RunAsync(new Seed("hello"));

        var produced = Assert.Single(result.Context.List<Answer>());
        Assert.StartsWith("hello:", produced.Data.Text);
        Assert.Null(flow.Validate().FirstOrDefault());
    }

    [Fact]
    public async Task NodeContext_Rejects_A_Port_That_Is_Not_Bound()
    {
        var flow = new Flow("unbound-port");
        var seed = flow.Input<Seed>();
        var other = flow.Input<Answer>();
        var node = flow.Node<Answer>("answer", ctx =>
        {
            _ = ctx.Get<Answer>(other);
            return new Answer("never");
        }, Inputs.Of(("seed", seed)));
        flow.Output(node);

        var exception = await Assert.ThrowsAsync<NodeExecutionException>(() =>
            flow.BuildApplication().RunAsync(new Seed("go")));
        var inner = Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains("not bound", inner.Message);
    }

    [Fact]
    public async Task Parallel_Execution_Really_Overlaps_Synchronous_Nodes()
    {
        var arrived = new CountdownEvent(2);
        var flow = new Flow("sync-parallel");
        var seed = flow.Input<Seed>();
        Func<NodeContext, NodeOutput<Answer>> WaitForSibling(string name) => ctx =>
        {
            arrived.Signal();
            if (!arrived.Wait(TimeSpan.FromSeconds(2)))
            {
                throw new InvalidOperationException("sibling did not run in parallel");
            }
            return new Answer(name + ":" + ctx.Value<Seed>("seed").Text);
        };
        var first = flow.Node<Answer>("first", WaitForSibling("first"), Inputs.Of(("seed", seed)), priority: 0);
        flow.Node<Answer>("second", WaitForSibling("second"), Inputs.Of(("seed", seed)), priority: 1);
        flow.Output(first);

        var result = await flow.BuildApplication(new RunConfig { MaxConcurrency = 2 })
            .RunAsync(new Seed("go"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.Context.List<Answer>().Count);
        Assert.True(arrived.IsSet);
    }

    [Fact]
    public async Task FailLoud_In_Parallel_Cancels_Siblings_With_NodeExecutionException()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flow = new Flow("parallel-fail");
        var seed = flow.Input<Seed>();
        var slow = flow.Node<Answer>("slow", async ctx =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ctx.CancellationToken);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }
            return new Answer("slow");
        }, Inputs.Of(("seed", seed)), priority: 0);
        var boom = flow.Node<Answer>("boom", async ctx =>
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), ctx.CancellationToken);
            await Task.Delay(20, ctx.CancellationToken);
            throw new InvalidOperationException("boom");
        }, Inputs.Of(("seed", seed)), priority: 1);
        flow.Output(slow);
        flow.Output(boom);

        var context = new Context();
        context.Create(new Seed("go"), "seed");
        var exception = await Assert.ThrowsAsync<NodeExecutionException>(() =>
            flow.BuildApplication(new RunConfig { MaxConcurrency = 2 }).RunAsync(context));

        Assert.Equal("boom", exception.NodeName);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, context.Version);
    }

    [Fact]
    public async Task Direct_Mutations_Are_Uncommitted_Seeds_And_Do_Not_Bump_Version()
    {
        var context = new Context();
        var seed = context.Create(new Seed("go"), "seed");
        context.Update(seed, new Seed("changed"));
        context.Create(new Answer("tail"), "tail");

        Assert.Equal(0, context.Version);
        Assert.Null(context.HeadId);
        Assert.Empty(context.Commits);
        Assert.Equal("changed", context.Require<Seed>("seed").Data.Text);
        var history = context.VersionHistory("seed");
        Assert.Equal(2, history.Count);
        Assert.All(history, version => Assert.Null(version.CommitId));
    }

    [Fact]
    public void Context_Uses_Injected_TimeProvider_For_Timestamps()
    {
        var clock = new FrozenClock();
        var context = new Context(clock);
        var artifact = context.Create(new Seed("go"), "seed");

        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), artifact.CreatedAt);

        var patch = new Patch();
        patch.Create(new Answer("yes"), "answer:1");
        var commit = context.ApplyPatch(patch);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), commit!.Timestamp);
    }

    [Fact]
    public void Artifact_Equality_Uses_Id_Version_And_Hash_Not_Reference()
    {
        var context = new Context();
        var created = context.Create(new Answer("same"), "answer:1");
        var fetched = context.Require<Answer>("answer:1");
        var foreign = new Context().Create(new Answer("same"), "answer:1");
        var updated = context.Update(created, new Answer("changed"));

        Assert.Same(created, fetched);
        Assert.Equal(created, foreign);
        Assert.NotSame(created, foreign);
        Assert.NotEqual(created, updated);
        Assert.Equal(2, updated.Version);
    }

    [Fact]
    public void Canonical_Json_Normalizes_Equal_Numeric_Values()
    {
        var typed = Hashing.ContentHash(new { X = 1.0, Y = 2.5 });
        using var parsed = JsonDocument.Parse("{\"x\": 1, \"y\": 2.50}");
        var fromJson = Hashing.ContentHash(parsed.RootElement);

        Assert.Equal(typed, fromJson);
        Assert.Equal(Hashing.ContentHash(new { X = 0.0 }), Hashing.ContentHash(new { X = -0.0 }));
    }

    [Fact]
    public void ArtifactTypes_Resolve_Only_Explicitly_Registered_Types()
    {
        var id = "Reactifact.Tests.QualityTests.Unregistered";

        Assert.False(ArtifactTypes.TryResolve(id, out _));
        ArtifactTypes.Register<Unregistered>();
        Assert.True(ArtifactTypes.TryResolve(id, out var type));
        Assert.Equal(typeof(Unregistered), type);
    }

    [Fact]
    public void NodeContext_Exposes_Only_The_ReadOnly_Context_Interface()
    {
        var property = typeof(NodeContext).GetProperty(nameof(NodeContext.Context));

        Assert.NotNull(property);
        Assert.Equal(typeof(IReadOnlyContext), property!.PropertyType);
        Assert.True(typeof(IReadOnlyContext).IsAssignableFrom(typeof(Context)));
        foreach (var forbidden in new[] { "ApplyPatch", "Create", "Update", "Delete", "ResolveQuestion", "Link" })
        {
            Assert.DoesNotContain(typeof(IReadOnlyContext).GetMethods(),
                method => method.Name == forbidden);
        }
    }
}
