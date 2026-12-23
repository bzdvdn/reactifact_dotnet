using System.Net;
using System.Text;
using Reactifact;
using Reactifact.Knowledge;

namespace Reactifact.Tests;

public class WebSourceAndIngestStepTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public int Calls { get; private set; }
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_respond(request));
        }
    }

    [Fact]
    public async Task WebSource_Fetches_Lazily_Ranks_And_Resolves_Text()
    {
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            var html = url.EndsWith("pricing", StringComparison.Ordinal)
                ? "<html><head><title>Pricing</title><script>x()</script></head><body><nav>menu</nav><p>GPU cost is $3580 per month.</p></body></html>"
                : "<html><head><title>Auth</title></head><body><p>Use bearer tokens for authentication.</p></body></html>";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };
        });
        using var client = new HttpClient(handler);
        using var source = new WebSource(client: client);
        source.AddUrl("https://docs.test/pricing");
        source.AddUrl("https://docs.test/pricing");
        source.AddUrl("https://docs.test/auth");
        Assert.Equal(2, source.Urls.Count);
        Assert.Equal(0, handler.Calls);
        Assert.False(source.Preferred);

        var refs = await source.SearchAsync("gpu cost", limit: 1);
        var hit = Assert.Single(refs);
        Assert.Equal("https://docs.test/pricing", hit.Locator);
        Assert.Equal("Pricing", hit.Title);
        Assert.Equal("web", hit.SourceId);
        Assert.DoesNotContain("menu", hit.Excerpt);
        Assert.Equal(2, handler.Calls);
        var again = await source.SearchAsync("authentication", limit: 5);
        Assert.Equal("https://docs.test/auth", again[0].Locator);
        Assert.Equal(2, handler.Calls);
        var text = Assert.IsType<string>(await source.ResolveAsync(hit));
        Assert.Contains("GPU cost is $3580", text);
        Assert.DoesNotContain("script", text);
    }

    [Fact]
    public async Task WebSource_Throws_On_Http_Error()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var source = new WebSource(["https://docs.test/missing"], client: client);
        await Assert.ThrowsAsync<HttpRequestException>(() => source.SearchAsync("x").AsTask());
    }

    [Fact]
    public async Task IngestStep_Runs_Pipeline_As_Flow_Node_And_Emits_Report_Artifact()
    {
        var pipeline = new KnowledgePipeline(
            InMemoryConnector.FromText(new Dictionary<string, string>
            {
                ["guide.md"] = "# Guide\n\nKnowledge ingestion steps work.",
            }, "docs"),
            new HashEmbedder(16),
            index: new MemoryIndex());
        var flow = new Flow("ingest-flow");
        var request = flow.Input<IngestRequest>();
        var step = flow.AddIngestStep(pipeline, request);
        flow.Output(step);
        var result = await flow.BuildApplication().RunAsync(new IngestRequest());
        var report = result.Context.Require<IngestReportArtifact>("ingest:docs");
        Assert.Equal("docs", report.Data.SourceId);
        Assert.Equal(1, report.Data.DocumentsIngested);
        Assert.Equal(1, report.Data.ChunksIndexed);
        Assert.Equal(IngestStatus.Ok, report.Data.Status);
        Assert.Equal(1, await ((ICountableIndex)pipeline.Index).CountAsync());
    }
}
