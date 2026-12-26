using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Reactifact.A2A;

namespace Reactifact.Tests;

public class StableReleaseTests
{
    private sealed record Seed(string Text);
    private sealed record Answer(string Text);

    private sealed class AsyncTraceStore : IAsyncTraceStore
    {
        public int AsyncSaves { get; private set; }
        public int SyncSaves { get; private set; }

        public void Save(RunTrace trace) => SyncSaves++;

        public ValueTask SaveAsync(RunTrace trace, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AsyncSaves++;
            return ValueTask.CompletedTask;
        }

        public RunTrace? Latest() => null;
        public RunTrace? Get(string id) => null;
        public IReadOnlyList<RunTrace> List() => [];
        public void Clear() { }

        public ValueTask<RunTrace?> LatestAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<RunTrace?>(null);
        public ValueTask<RunTrace?> GetAsync(string id, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<RunTrace?>(null);
        public ValueTask<IReadOnlyList<RunTrace>> ListAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<RunTrace>>([]);
        public ValueTask ClearAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Runtime_Awaits_Async_Trace_Store_Instead_Of_Blocking_Save()
    {
        var flow = new Flow("async-trace");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("answer", ctx => new Answer("done"), Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var store = new AsyncTraceStore();
        var app = flow.BuildApplication(new RunConfig { Traces = true, TraceStore = store });

        var result = await app.RunAsync(new Seed("go"));

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        Assert.Equal(1, store.AsyncSaves);
        Assert.Equal(0, store.SyncSaves);
    }

    [Fact]
    public async Task Node_Direct_Context_Mutation_During_Generation_Fails()
    {
        var context = new Context();
        context.Create(new Seed("go"));
        var flow = new Flow("generation-guard");
        var seed = flow.Input<Seed>();
        var answer = flow.Node<Answer>("bad", ctx =>
        {
            context.Create(new Answer("sneaky"));
            return new Answer("ok");
        }, Inputs.Of(("seed", seed)));
        flow.Output(answer);
        var app = flow.BuildApplication();

        var error = await Assert.ThrowsAsync<NodeExecutionException>(() => app.RunAsync(context));
        Assert.Contains("node generation", error.InnerException!.Message, StringComparison.Ordinal);
        Assert.Null(context.Get<Answer>("answer"));
    }

    private static Application BuildA2AApp()
    {
        var flow = new Flow("a2a-auth");
        var message = flow.Input<A2AUserMessage>();
        var answer = flow.Node<Answer>("echo",
            ctx => new Answer(ctx.Get<A2AUserMessage>("msg").Data.Text.ToUpperInvariant()),
            Inputs.Of(("msg", message)));
        flow.Output(answer);
        return flow.BuildApplication(new RunConfig { Resources = new RuntimeResources(), Traces = false });
    }

    private static bool HasAuthorizeMetadata(WebApplication web) =>
        ((IEndpointRouteBuilder)web).DataSources
            .SelectMany(source => source.Endpoints)
            .Any(endpoint => endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null);

    [Fact]
    public void MapA2A_Follows_Secure_By_Default_Authorization_Convention()
    {
        var app = BuildA2AApp();

        var securedBuilder = WebApplication.CreateBuilder();
        securedBuilder.Logging.ClearProviders();
        securedBuilder.Services.AddAuthorization();
        var secured = securedBuilder.Build();
        secured.MapA2A(app);
        Assert.True(HasAuthorizeMetadata(secured));

        var anonymousBuilder = WebApplication.CreateBuilder();
        anonymousBuilder.Logging.ClearProviders();
        anonymousBuilder.Services.AddAuthorization();
        var anonymous = anonymousBuilder.Build();
        anonymous.MapA2A(app, options => options.RequireAuthorization = false);
        Assert.False(HasAuthorizeMetadata(anonymous));
    }

    [Fact]
    public async Task A2A_Rejects_RequestBody_Over_Configured_Limit()
    {
        var app = BuildA2AApp();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapA2A(app, options =>
        {
            options.Name = "limited";
            options.RequireAuthorization = false;
            options.MaxRequestBodyBytes = 32;
        });
        await web.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
            var payload = """{"jsonrpc":"2.0","id":1,"method":"message/send","params":{"message":{"role":"user","parts":[{"kind":"text","text":"hello"}]}}}""";
            using var response = await client.PostAsync("/", new StringContent(payload, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        finally
        {
            await web.StopAsync();
            await web.DisposeAsync();
        }
    }
}
