using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.ApprovalGateExample;
using Reactifact.ChatExampleNamespace;
using Reactifact.FlowQuickstartExample;
using Reactifact.ToolLoopPolicyExample;
using ApprovalGate = Reactifact.ApprovalGateExample.ApprovalGateExample;
using ChatDemo = Reactifact.ChatExampleNamespace.ChatExample;
using FlowQuickstart = Reactifact.FlowQuickstartExample.FlowQuickstartExample;
using PolicyDemo = Reactifact.ToolLoopPolicyExample.ToolLoopPolicyExample;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class V051VideoAndSmallExamplesTests
{
    private sealed class Handler(Func<HttpRequestMessage, byte[], HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body)> Requests { get; } = [];
        public List<Dictionary<string, string>> Headers { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Requests.Add((request.Method.Method, request.RequestUri!.ToString(), Encoding.UTF8.GetString(bytes)));
            Headers.Add(request.Headers.ToDictionary(
                pair => pair.Key, pair => string.Join(",", pair.Value), StringComparer.OrdinalIgnoreCase));
            return respond(request, bytes);
        }
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task Video_Providers_Submit_Poll_Fetch_And_Download()
    {
        var soraHandler = new Handler((request, body) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var payload = Encoding.UTF8.GetString(body);
                Assert.Contains("a cat in space", payload);
                Assert.Contains("1920x1080", payload);
                return Json("""{"id":"video_1","status":"queued"}""");
            }
            if (request.RequestUri!.ToString().EndsWith(".mp4", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0, 1, 2, 3]) };
            }
            return Json("""{"id":"video_1","status":"completed","output":{"url":"https://cdn.example/v.mp4"}}""");
        });
        var sora = new SoraVideoProvider("sk", httpClient: new HttpClient(soraHandler));
        var taskId = await sora.GenerateAsync("a cat in space", size: "1920x1080");
        Assert.Equal("video_1", taskId);
        var result = await sora.PollAsync(taskId, TimeSpan.FromSeconds(5), TimeSpan.Zero);
        Assert.Equal("completed", result.Status);
        Assert.Equal("https://cdn.example/v.mp4", result.Url);
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, await sora.DownloadAsync(result));
        Assert.DoesNotContain("authorization", soraHandler.Headers[^1].Keys);
        Assert.DoesNotContain(soraHandler.Headers[^1].Values, value => value.Contains("sk", StringComparison.Ordinal));

        var blockedHandler = new Handler((_, _) =>
            Json("""{"id":"video_2","status":"completed","output":{"url":"http://169.254.169.254/latest.mp4"}}"""));
        var blocked = new SoraVideoProvider("sk", httpClient: new HttpClient(blockedHandler));
        var blockedResult = await blocked.FetchAsync("video_2");
        await Assert.ThrowsAsync<ArgumentException>(async () => await blocked.DownloadAsync(blockedResult));

        var embedded = await sora.DownloadAsync(new VideoResult { Id = "x", Status = "completed", Data = [9, 8] });
        Assert.Equal(new byte[] { 9, 8 }, embedded);

        var failed = new SoraVideoProvider("sk", httpClient: new HttpClient(new Handler((_, _) =>
            Json("""{"id":"video_2","status":"failed","output":{"error":"boom"}}"""))));
        var failedResult = await failed.PollAsync("video_2", TimeSpan.FromSeconds(5), TimeSpan.Zero);
        Assert.Equal("failed", failedResult.Status);
        Assert.Equal("boom", failedResult.Error);

        var runway = new RunwayVideoProvider("rw", httpClient: new HttpClient(new Handler((request, _) =>
            request.Method == HttpMethod.Post ? Json("""{"id":"rw_1"}""") : Json("""{"status":"SUCCEEDED"}"""))));
        Assert.Equal("rw_1", await runway.GenerateAsync("busy city"));
        Assert.Equal("completed", (await runway.PollAsync("rw_1", TimeSpan.FromSeconds(3), TimeSpan.Zero)).Status);

        var luma = new LumaVideoProvider("luma", httpClient: new HttpClient(new Handler((request, _) =>
            request.Method == HttpMethod.Post ? Json("""{"id":"luma_1"}""") : Json("""{"id":"luma_1","state":"completed","assets":{"video":"https://cdn.luma/v.mp4"}}"""))));
        Assert.Equal("luma_1", await luma.GenerateAsync("waves"));
        var lumaResult = await luma.FetchAsync("luma_1");
        Assert.Equal("completed", lumaResult.Status);
        Assert.Equal("https://cdn.luma/v.mp4", lumaResult.Url);

        var openRouter = new OpenRouterVideoProvider("or", httpClient: new HttpClient(new Handler((request, _) =>
            request.Method == HttpMethod.Post ? Json("""{"id":"gen_1"}""") : Json("""{"id":"gen_1","out":[{"video_url":"https://cdn.or/v.mp4"}]}"""))));
        Assert.Equal("gen_1", await openRouter.GenerateAsync("drone over city"));
        var openRouterResult = await openRouter.FetchAsync("gen_1");
        Assert.Equal("completed", openRouterResult.Status);
        Assert.Equal("https://cdn.or/v.mp4", openRouterResult.Url);

        var saved = new[] { "VIDEO_PROVIDER", "RUNWAY_API_KEY", "VIDEO_API_KEY", "LUMA_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "VIDEO_MODEL", "VIDEO_BASE_URL" }
            .ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var key in saved.Keys) Environment.SetEnvironmentVariable(key, null);
            Environment.SetEnvironmentVariable("VIDEO_PROVIDER", "runway");
            Environment.SetEnvironmentVariable("RUNWAY_API_KEY", "rw-env");
            var envProvider = MediaProviders.VideoFromEnvironment();
            Assert.IsType<RunwayVideoProvider>(envProvider);
            Environment.SetEnvironmentVariable("VIDEO_PROVIDER", "luma");
            Environment.SetEnvironmentVariable("LUMA_API_KEY", "luma-env");
            Assert.IsType<LumaVideoProvider>(MediaProviders.VideoFromEnvironment());
            Environment.SetEnvironmentVariable("VIDEO_PROVIDER", "openrouter");
            Environment.SetEnvironmentVariable("OPENROUTER_API_KEY", "or-env");
            Assert.IsType<OpenRouterVideoProvider>(MediaProviders.VideoFromEnvironment());
            Environment.SetEnvironmentVariable("VIDEO_PROVIDER", "sora");
            Assert.Null(MediaProviders.VideoFromEnvironment());
        }
        finally
        {
            foreach (var pair in saved) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }

    [Fact]
    public async Task FlowQuickstart_ApprovalGate_Chat_And_ToolLoopPolicy_Work()
    {
        var quick = await FlowQuickstart.BuildFlow().BuildApplication().RunAsync(new Ticket("I need a refund for order 42"));
        Assert.Equal("approve: I need a refund for order 42", quick.Require<Reply>().Data.Text);
        Assert.Single(quick.Context.Related(quick.Require<Reply>().Id, Relations.SupportedBy));

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await FlowQuickstart.RunAsync([], output, error));
        Assert.Contains("approve: I need a refund", output.ToString());
        Assert.Contains("supported_by:", output.ToString());

        Assert.NotNull(ApprovalGate.ParseApproval("yes"));
        Assert.Null(ApprovalGate.ParseApproval("maybe later"));
        var approvalChat = ApprovalGate.BuildChat();
        var waiting = await approvalChat.InvokeAsync("checkout", "demo");
        Assert.True(waiting.Waiting);
        Assert.Contains("Deploy 'checkout' to production?", waiting.Reply);
        var unclear = await approvalChat.InvokeAsync("maybe later", "demo");
        Assert.True(unclear.Waiting);
        var deployed = await approvalChat.InvokeAsync("yes, ship it", "demo");
        Assert.False(deployed.Waiting);
        Assert.Equal("deployed 'checkout'", deployed.Reply);
        var deniedChat = ApprovalGate.BuildChat();
        await deniedChat.InvokeAsync("checkout", "deny");
        var denied = await deniedChat.InvokeAsync("no, stop", "deny");
        Assert.False(denied.Waiting);
        Assert.Equal("Deployment declined.", denied.Reply);

        output = new StringWriter();
        Assert.Equal(0, await ApprovalGate.RunAsync([], output, error));
        Assert.Contains("waiting: True · Deploy 'checkout' to production?", output.ToString());
        Assert.Contains("answer: deployed 'checkout'", output.ToString());

        var chat = ChatDemo.BuildChat();
        foreach (var turn in ChatDemo.Turns)
        {
            var result = await chat.InvokeAsync(turn, "demo-chat");
            Assert.Equal("[echo] " + turn, result.Reply);
        }
        output = new StringWriter();
        Assert.Equal(0, await ChatDemo.RunAsync([], output, error));
        Assert.Contains("thread kept: 4 (ChatMemory keep=4)", output.ToString());
        Assert.Contains("user: thanks!", output.ToString());
        var transcriptTail = output.ToString().Split("transcript (the window that survives):")[1];
        Assert.Contains("user: thanks!", transcriptTail);
        Assert.DoesNotContain("what's the refund policy?", transcriptTail);

        var policy = await PolicyDemo.RunScenarioAsync();
        Assert.Equal(ToolLoopStatus.Completed, policy.Status);
        Assert.Equal("README.md is ready; deletion was blocked by policy.", policy.FinalText);
        Assert.Equal(["read_file", "delete_file"], policy.ToolsUsed.ToArray());
        Assert.Contains(policy.Observations, obs => obs.Call.Name == "delete_file" && obs.Error.Contains("explicit approval"));
        output = new StringWriter();
        Assert.Equal(0, await PolicyDemo.RunAsync([], output, error));
        Assert.Contains("blocked: delete_file", output.ToString());
        Assert.Contains("folded=1", output.ToString());
    }
}
