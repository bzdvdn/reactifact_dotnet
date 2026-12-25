using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Reactifact;
using Reactifact.AI;
using Reactifact.Support;

namespace Reactifact.Tests;

public class SupportExampleTests
{
    private static async Task<(Context Context, RunResult Result)> RunOnceAsync(
        string text,
        Application? app = null)
    {
        var application = app ?? SupportFlow.BuildApplication(traces: true);
        var context = new Context();
        context.Create(SupportChat.Seed(text));
        var result = await application.RunAsync(context);
        return (context, result);
    }

    [Fact]
    public async Task Support_AutoRefund_Computes_Amount_Without_Model_And_Traces_Tool()
    {
        var (_, result) = await RunOnceAsync(
            "My AeroPress arrived cracked. Order ORD-1042 — can I get a refund?");

        Assert.Equal(RunOutcome.Completed, result.Outcome);
        var reply = result.Require<Reply>().Data;
        Assert.True(reply.Approved);
        Assert.False(reply.NeedsApproval);
        Assert.False(reply.Escalated);
        Assert.Equal("ORD-1042", reply.OrderId);
        Assert.Equal(89, reply.Amount);
        Assert.Contains("$89.00", reply.Text);
        Assert.Equal(["policy.md"], reply.Citations);
        var tool = Assert.Single(result.Trace!.ToolCalls);
        Assert.Equal("fetch_order", tool.Name);
        Assert.True(tool.Succeeded);
        Assert.Empty(result.Trace.LlmCalls);
    }

    [Fact]
    public async Task Support_ManagerApproval_Pauses_And_Resumes_After_Resolution()
    {
        var app = SupportFlow.BuildApplication(traces: true);
        var (context, first) = await RunOnceAsync("I'd like a refund for ORD-2087.", app);

        Assert.Null(first.Latest<Reply>());
        var pending = Assert.Single(context.PendingQuestions());
        Assert.Equal(QuestionKind.Approval, pending.Data.Kind);
        Assert.Equal(ArtifactTypes.IdOf<ApprovalDecision>(), pending.Data.AnswerTypeId);
        Assert.Contains("$349.00", pending.Data.Question);
        Assert.Equal("ORD-2087", pending.Data.Notes!["order_id"]);
        Assert.Equal(349.0, pending.Data.Notes["amount"]);
        var last = SupportChat.State(first) as Dictionary<string, object?>;
        Assert.True((bool)last!["waiting"]!);

        var parsed = Assert.IsType<ApprovalDecision>(
            SupportChat.PendingAnswer("yes, approve it", pending.Data.AnswerTypeId));
        Assert.True(parsed.Allows);
        context.ResolveQuestion(pending.Id, parsed);
        var second = await app.RunAsync(context);

        var reply = second.Require<Reply>().Data;
        Assert.True(reply.Approved);
        Assert.True(reply.Escalated);
        Assert.Equal(ApprovalState.Approved, reply.ApprovalState);
        Assert.Equal(349, reply.Amount);
        Assert.Contains("manager approved", reply.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$349.00", reply.Text);
        Assert.Empty(context.PendingQuestions());
    }

    [Fact]
    public async Task Support_Manager_Denial_Produces_NotApproved_Reply()
    {
        var app = SupportFlow.BuildApplication();
        var (context, _) = await RunOnceAsync("I'd like a refund for ORD-2087.", app);
        var pending = Assert.Single(context.PendingQuestions());
        var denied = Assert.IsType<ApprovalDecision>(
            SupportChat.PendingAnswer("no, decline it", pending.Data.AnswerTypeId));
        Assert.False(denied.Allows);
        context.ResolveQuestion(pending.Id, denied);

        var result = await app.RunAsync(context);

        var reply = result.Require<Reply>().Data;
        Assert.False(reply.Approved);
        Assert.True(reply.Escalated);
        Assert.Equal(ApprovalState.Rejected, reply.ApprovalState);
        Assert.Contains("did not approve", reply.Text);
        Assert.Contains("no, decline it", reply.Text);
    }

    [Theory]
    [InlineData("I want to return ORD-3301, it's been a while.", "outside the 30-day refund window")]
    [InlineData("Can I refund ORD-4410?", "is in transit")]
    [InlineData("Please refund ORD-9999.", "couldn't find order ORD-9999")]
    [InlineData("I want my money back", "need an order id")]
    public async Task Support_NonRefundable_Cases_Reply_Deterministically(string question, string expected)
    {
        var (_, result) = await RunOnceAsync(question);

        var reply = result.Require<Reply>().Data;
        Assert.False(reply.Approved);
        Assert.False(reply.NeedsApproval);
        Assert.Contains(expected, reply.Text);
        Assert.Equal(0, reply.Amount);
    }

    [Fact]
    public async Task Support_Optional_Llm_May_Rephrase_But_Cannot_Drop_Verified_Facts()
    {
        var good = new FakeLLMProvider();
        good.Enqueue(LLMResponse.Text("Great news: your $89.00 refund for order ORD-1042 is approved. It will be returned to your original payment method in 3–5 business days.", "fake"));
        var (_, goodResult) = await RunOnceAsync(
            "Refund ORD-1042 please", SupportFlow.BuildApplication(provider: good, traces: true));
        Assert.StartsWith("Great news", goodResult.Require<Reply>().Data.Text);
        Assert.Single(goodResult.Trace!.LlmCalls);

        var bad = new FakeLLMProvider();
        bad.Enqueue(LLMResponse.Text("Refund ORD-1042 is approved.", "fake"));
        var (_, badResult) = await RunOnceAsync(
            "Refund ORD-1042 please", SupportFlow.BuildApplication(provider: bad, traces: true));
        Assert.Contains("$89.00", badResult.Require<Reply>().Data.Text);
    }

    [Fact]
    public void Support_PendingAnswer_Parses_Only_Approval_Answers()
    {
        var typeId = ArtifactTypes.IdOf<ApprovalDecision>();
        Assert.Null(SupportChat.PendingAnswer("yes", "other"));
        Assert.Null(SupportChat.PendingAnswer("maybe later", typeId));
        Assert.True(Assert.IsType<ApprovalDecision>(SupportChat.PendingAnswer("approve", typeId)).Allows);
        Assert.False(Assert.IsType<ApprovalDecision>(SupportChat.PendingAnswer("reject", typeId)).Allows);
    }

    [Fact]
    public async Task Support_Chat_Stream_Reports_Progress_And_Renders_In_Web_Ui()
    {
        await using var web = SupportServer.BuildWebApplication(
            url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var first = await client.PostAsync(
            "/chat/stream",
            Json("{\"sessionId\":\"s-stream\",\"message\":\"I'd like a refund for ORD-2087.\"}"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.StartsWith("text/event-stream", first.Content.Headers.ContentType!.ToString());
        var firstBody = await first.Content.ReadAsStringAsync();
        Assert.Contains("event: status", firstBody);
        Assert.Contains("Searching the refund policy…", firstBody);
        Assert.Contains("Waiting for manager approval…", firstBody);
        Assert.Contains("event: message", firstBody);
        Assert.Contains("\"waiting\":true", firstBody);

        var second = await client.PostAsync(
            "/chat/stream",
            Json("{\"sessionId\":\"s-stream\",\"message\":\"yes, approve it\"}"));
        var secondBody = await second.Content.ReadAsStringAsync();
        Assert.Contains("Finalizing the approved refund…", secondBody);
        Assert.Contains("$349.00", secondBody);
        Assert.Contains("\"waiting\":false", secondBody);

        var home = await client.GetStringAsync("/");
        Assert.Contains("/chat/stream", home);
        Assert.Contains("spinner", home);
    }

    [Fact]
    public async Task Support_Web_Chat_And_Trace_Ui_Work_End_To_End()
    {
        await using var web = SupportServer.BuildWebApplication(url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var home = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Contains("Northstar Support", await home.Content.ReadAsStringAsync());

        var first = await client.PostAsync("/chat", Json("{\"sessionId\":\"support-1\",\"message\":\"I'd like a refund for ORD-2087.\"}"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using (var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync()))
        {
            Assert.True(firstJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("Manager approval", firstJson.RootElement.GetProperty("pendingQuestion").GetString());
            Assert.Equal(349, firstJson.RootElement.GetProperty("data").GetProperty("last").GetProperty("amount").GetDouble());
            Assert.Equal("ORD-2087", firstJson.RootElement.GetProperty("data").GetProperty("last").GetProperty("order_id").GetString());
        }

        var history = await client.GetAsync("/chat/history/support-1");
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        using (var historyJson = JsonDocument.Parse(await history.Content.ReadAsStringAsync()))
        {
            Assert.Contains(
                historyJson.RootElement.GetProperty("artifacts").EnumerateArray(),
                artifact => artifact.GetProperty("type").GetString()!.EndsWith(".PendingQuestion", StringComparison.Ordinal));
        }

        var second = await client.PostAsync("/chat", Json("{\"sessionId\":\"support-1\",\"message\":\"yes, approve it\"}"));
        using (var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync()))
        {
            Assert.False(secondJson.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Contains("$349.00", secondJson.RootElement.GetProperty("reply").GetString());
            Assert.True(secondJson.RootElement.GetProperty("data").GetProperty("last").GetProperty("approved").GetBoolean());
            Assert.True(secondJson.RootElement.GetProperty("data").GetProperty("last").GetProperty("escalated").GetBoolean());
        }

        var traces = await client.GetAsync("/api/traces");
        using (var tracesJson = JsonDocument.Parse(await traces.Content.ReadAsStringAsync()))
        {
            Assert.True(tracesJson.RootElement.GetArrayLength() >= 2);
        }
        var ui = await client.GetAsync("/ui");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("/traces/assets/app.css", await ui.Content.ReadAsStringAsync());
        var tracesPage = await client.GetStringAsync("/traces");
        Assert.Contains("/traces/assets/app.css", tracesPage);
        Assert.Contains("/api/ui/traces", tracesPage);
        using (var columns = JsonDocument.Parse(await client.GetStringAsync("/api/ui/columns")))
        {
            Assert.Equal(4, columns.RootElement.GetProperty("total").GetInt32());
            Assert.Equal("User message", columns.RootElement.GetProperty("items")[0].GetProperty("label").GetString());
        }
        var health = await client.GetStringAsync("/health");
        Assert.Contains("\"ok\":true", health);
    }

    [Fact]
    public async Task Support_Receipt_Surfaces_PreRegistered_Expectations_And_Versions()
    {
        var (context, _) = await RunOnceAsync("refund ORD-1042", SupportFlow.BuildApplication(traces: true));
        var reply = SupportReceipt.LatestReply(context);
        Assert.NotNull(reply);
        var manifest = SupportFlow.BuildFlow().ExpectationManifest();
        Assert.Equal(
            new[] { "refund-non-negative", "refund-supported-currency" },
            manifest.Expectations.Select(expectation => expectation.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        var seeded = context.Latest<ExpectationManifest>();
        Assert.NotNull(seeded);
        Assert.Equal(manifest.ManifestSha256, seeded!.Data.ManifestSha256);

        var report = SupportReceipt.Build(context, reply!);
        Assert.Equal(Audit.HashAlgorithm, report.HashAlgorithm);
        Assert.Equal(Audit.CanonicalizationVersion, report.HashCanonicalization);
        Assert.False(string.IsNullOrEmpty(report.HashScope));
        Assert.False(string.IsNullOrEmpty(report.CodeVersion));
        Assert.Equal(SupportReceipt.PromptVersion, report.PromptVersion);
        var decision = context.Latest<Decision>();
        Assert.NotNull(decision);
        Assert.Equal(decision!.Data.PolicyVersion, report.Metadata["policy_version"]);
        var manifestReport = Assert.Single(report.ExpectationManifests);
        Assert.Equal(manifest.ManifestSha256, manifestReport.ManifestSha256);
        Assert.Empty(report.ExpectationResults);

        var summary = SupportReceipt.Summary(report);
        Assert.Contains(summary, line => line.Contains(Audit.CanonicalizationVersion, StringComparison.Ordinal));
        Assert.Contains(summary, line => line.Contains("expectations: manifest=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Support_Expectation_Blocks_Unsupported_Currency()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-support-expectations",
            Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var file in new[] { "policy.json", "policy.md", "orders.json" })
            {
                File.Copy(Path.Combine(SupportFlow.DefaultDataDir, file), Path.Combine(directory, file));
            }
            var ordersPath = Path.Combine(directory, "orders.json");
            var orders = JsonNode.Parse(File.ReadAllText(ordersPath))!.AsArray();
            orders[0]!["currency"] = "XYZ";
            File.WriteAllText(ordersPath, orders.ToJsonString());

            var app = SupportFlow.BuildApplication(dataDir: directory, traces: true);
            var context = new Context();
            context.Create(SupportChat.Seed("refund ORD-1042"));

            var error = await Assert.ThrowsAsync<ExpectationViolation>(() => app.RunAsync(context));

            Assert.Contains("refund-supported-currency", error.Message, StringComparison.Ordinal);
            Assert.Null(context.Latest<Decision>());
            Assert.Null(context.Latest<ExpectationResult>());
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
    public void Support_Receipt_Matches_Decision_To_Reply_Query()
    {
        var context = new Context();
        var reply = context.Create(
            new Reply { OrderId = "ORD-1", QueryId = "q1", Text = "first" },
            "reply:1");
        context.Create(new Decision
        {
            OrderId = "ORD-1",
            QueryId = "q1",
            Approved = true,
            Amount = 10,
            Reason = "ok",
            WindowDays = 30,
            AutoRefundLimit = 100,
            PolicyVersion = "policy-1",
            RefundKey = "refund:ORD-1",
        }, "decision:ORD-1");
        context.Create(new Decision
        {
            OrderId = "ORD-2",
            QueryId = "q2",
            Approved = true,
            Amount = 20,
            Reason = "ok",
            WindowDays = 30,
            AutoRefundLimit = 100,
            PolicyVersion = "policy-2",
            RefundKey = "refund:ORD-2",
        }, "decision:ORD-2");

        var report = SupportReceipt.Build(context, reply);

        Assert.Equal("policy-1", report.Metadata["policy_version"]);
    }

    [Fact]
    public async Task Support_Web_Receipt_Endpoint_Returns_Audit_Report()
    {
        await using var web = SupportServer.BuildWebApplication(
            url: "http://127.0.0.1:0", detectEnvironment: false);
        await web.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var chat = await client.PostAsync("/chat",
            Json("{\"sessionId\":\"receipt-s1\",\"message\":\"refund ORD-1042\"}"));
        Assert.Equal(HttpStatusCode.OK, chat.StatusCode);
        using var receipt = JsonDocument.Parse(await client.GetStringAsync("/api/support/receipt/receipt-s1"));
        Assert.Equal("sha256", receipt.RootElement.GetProperty("hashAlgorithm").GetString());
        Assert.Equal(Audit.CanonicalizationVersion, receipt.RootElement.GetProperty("hashCanonicalization").GetString());
        Assert.False(string.IsNullOrEmpty(
            receipt.RootElement.GetProperty("metadata").GetProperty("policy_version").GetString()));
        var manifests = receipt.RootElement.GetProperty("expectationManifests");
        Assert.True(manifests.GetArrayLength() > 0);
        Assert.False(string.IsNullOrEmpty(manifests[0].GetProperty("manifestSha256").GetString()));
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/support/receipt/missing")).StatusCode);
    }

    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");
}
