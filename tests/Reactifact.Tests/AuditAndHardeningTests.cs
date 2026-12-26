using System.Text.Json;
using Microsoft.Data.Sqlite;
using Reactifact;
using Reactifact.AI;
using Reactifact.Demo;
using Reactifact.Sqlite;
using Reactifact.Support;
using Answer = Reactifact.Demo.Answer;
using SupportQuestion = Reactifact.Support.Question;

namespace Reactifact.Tests;

[Collection("GlobalState")]
public class AuditAndHardeningTests
{
    private sealed class StubModelProvider(string model)
    {
        public string Model { get; } = model;
    }

    private sealed class StubProviderWrapper(StubModelProvider inner)
    {
        public StubModelProvider Inner { get; } = inner;
    }

    [Fact]
    public async Task Audit_BuildReport_Walks_Provenance_Sources_And_Version_Metadata()
    {
        var first = await DemoPipeline.RunAsync();
        var second = await DemoPipeline.RunAsync();
        var answer = first.Require<Answer>();
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(Audit.ContextHash(first.Context), Audit.ContextHash(second.Context));

        var previous = Environment.GetEnvironmentVariable("REACTIFACT_CODE_VERSION");
        try
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION", "git:abc1234");
            var report = Audit.BuildReport(
                first.Context,
                answer,
                sessionId: "s-1",
                modelId: "provider/model-1",
                promptVersion: "prompt:v2",
                metadata: new Dictionary<string, string> { ["policy_version"] = "policy:v3" });
            Assert.Equal("s-1", report.SessionId);
            Assert.Equal(first.Context.Version, report.ContextVersion);
            Assert.Equal(Audit.ContextHash(first.Context), report.ContextSha256);
            Assert.Equal("Answer", report.Answer.DataType);
            Assert.Equal(answer.Id, report.Answer.ArtifactId);
            Assert.Equal(Audit.ArtifactHash(answer), report.Answer.Sha256);
            Assert.NotEmpty(report.Provenance);
            Assert.Contains("transactions.csv", report.Sources);
            Assert.Contains("budget.csv", report.Sources);
            Assert.Contains("policy.md", report.Sources);
            Assert.Contains(report.Relations, edge => edge.Relation == Relations.CalculatedFrom);
            Assert.Contains(report.Relations, edge => edge.Relation == Relations.SupportedBy);
            Assert.Equal("git:abc1234", report.CodeVersion);
            Assert.Equal("provider/model-1", report.ModelId);
            Assert.Equal("prompt:v2", report.PromptVersion);
            Assert.Equal("policy:v3", report.Metadata["policy_version"]);

            var markdown = Audit.ReportToMarkdown(report);
            Assert.Contains("# Audit report", markdown);
            Assert.Contains("git:abc1234", markdown);
            Assert.Contains("provider/model-1", markdown);
            Assert.Contains("prompt:v2", markdown);
            Assert.Contains("policy_version=`policy:v3`", markdown);
            Assert.Contains("## Provenance", markdown);
            Assert.Contains("## Sources", markdown);
            Assert.Contains("transactions.csv", markdown);

            var json = Audit.ReportToJson(report, indented: false);
            using var document = JsonDocument.Parse(json);
            Assert.Equal("git:abc1234", document.RootElement.GetProperty("codeVersion").GetString());
            Assert.Equal("policy:v3", document.RootElement.GetProperty("metadata").GetProperty("policy_version").GetString());
            Assert.True(document.RootElement.GetProperty("sources").GetArrayLength() >= 3);

            var byId = Audit.BuildReport(first.Context, answer.Id, codeVersion: "explicit");
            Assert.Equal("explicit", byId.CodeVersion);
            Assert.Equal(report.Answer.ArtifactId, byId.Answer.ArtifactId);
            Assert.Throws<KeyNotFoundException>(() => { _ = Audit.BuildReport(first.Context, "missing-answer"); });
        }
        finally
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION", previous);
        }
    }

    [Fact]
    public async Task Audit_Defaults_Code_And_Model_Versions()
    {
        var previous = Environment.GetEnvironmentVariable("REACTIFACT_CODE_VERSION");
        try
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION", "  ");
            var code = Audit.DefaultCodeVersion();
            Assert.False(string.IsNullOrWhiteSpace(code));
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION", "git:deadbeef");
            Assert.Equal("git:deadbeef", Audit.DefaultCodeVersion());
        }
        finally
        {
            Environment.SetEnvironmentVariable("REACTIFACT_CODE_VERSION", previous);
        }

        var resources = new RuntimeResources();
        resources.Register(new StubProviderWrapper(new StubModelProvider("provider/model-x")));
        var context = new Context(resources);
        Assert.Equal("provider/model-x", Audit.DefaultModelId(context));
        resources.Set("model_id", "override/model-y");
        Assert.Equal("override/model-y", Audit.DefaultModelId(context));
        Assert.Equal("", Audit.DefaultModelId(new Context()));

        var plain = new Context();
        plain.Create(new Answer("x", new Dictionary<string, double>(), []), "a1");
        var report = Audit.BuildReport(plain, "a1");
        Assert.Equal("", report.SessionId);
        Assert.Equal("", report.PromptVersion);
        Assert.Empty(report.Provenance);
        Assert.Equal(Audit.DefaultCodeVersion(), report.CodeVersion);
    }

    [Fact]
    public async Task Support_Stable_Ids_Refund_Key_And_Approval_Binding_And_Ttl()
    {
        async Task<(Artifact<Decision> Decision, Decision Data)> RunAsync(string questionId)
        {
            var app = SupportFlow.BuildApplication(traces: true);
            var context = new Context();
            context.Create(new SupportQuestion("refund ORD-1042", "ORD-1042"), questionId);
            var result = await app.RunAsync(context);
            return (result.Context.Require<Decision>("decision:ORD-1042"), result.Require<Decision>().Data);
        }
        var first = await RunAsync("q-1");
        var second = await RunAsync("q-2");
        Assert.Equal("decision:ORD-1042", first.Decision.Id);
        Assert.Equal(first.Decision.Id, second.Decision.Id);
        Assert.NotEqual(first.Data.QueryId, second.Data.QueryId);
        Assert.NotEmpty(first.Data.PolicyVersion);
        Assert.Equal(first.Data.RefundKey, second.Data.RefundKey);
        Assert.Equal("refund:ORD-1042", first.Data.RefundKey);

        var app = SupportFlow.BuildApplication(traces: true);
        var context = new Context();
        context.Create(new SupportQuestion("refund ORD-2087", "ORD-2087"), "q-approval");
        var waiting = await app.RunAsync(context);
        var pending = Assert.Single(waiting.Context.PendingQuestions());
        var notes = pending.Data.Notes!;
        Assert.Equal("decision:ORD-2087", notes["decision_id"]);
        Assert.Equal(349.0, notes["amount"]);
        Assert.Equal(3600, Convert.ToInt32(notes["ttl_seconds"]));
        var decisionArtifact = waiting.Context.Require<Decision>("decision:ORD-2087");
        Assert.Equal(Audit.DataHash(decisionArtifact.Data), notes["decision_hash"]);
        Assert.Equal(Audit.HashAlgorithm, notes["decision_hash_algorithm"]);
        Assert.Equal(Audit.CanonicalizationVersion, notes["decision_hash_canonicalization"]);
        Assert.Equal(decisionArtifact.Data.PolicyVersion, notes["policy_version"]);
        Assert.Equal(decisionArtifact.Data.RefundKey, notes["refund_key"]);
        Assert.True(notes.ContainsKey("requested_at"));

        context.ResolveQuestion(pending.Id, new ApprovalDecision(true, "within policy"));
        var answeredResult = await app.RunAsync(context);
        Assert.Contains("manager approved", answeredResult.Require<Reply>().Data.Text, StringComparison.OrdinalIgnoreCase);
        var answered = answeredResult.Context.Require<PendingQuestion>(pending.Id);
        var finalDecision = answeredResult.Context.Require<Decision>("decision:ORD-2087");
        Assert.Equal("", SupportFlow.ApprovalRejection(answered, finalDecision));
        var requestedAt = DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(notes["requested_at"]));
        var expired = SupportFlow.ApprovalRejection(answered, finalDecision, requestedAt.AddSeconds(3601));
        Assert.Contains("expired", expired);
        var changed = answeredResult.Context.Update(finalDecision, finalDecision.Data with { Amount = 999.0 });
        var changedProblem = SupportFlow.ApprovalRejection(answered, changed);
        Assert.Contains("changed", changedProblem);
    }

    [Fact]
    public async Task Support_Wrong_Amount_From_Model_Falls_Back_And_TraceStore_Uses_Wal()
    {
        var wrong = new FakeLLMProvider();
        wrong.Enqueue(LLMResponse.Text("Polished: refund $999.00 for order ORD-1042 approved.", "fake"));
        var app = SupportFlow.BuildApplication(provider: wrong, traces: true);
        var context = new Context();
        context.Create(SupportChat.Seed("refund ORD-1042"));
        var result = await app.RunAsync(context);
        var decision = result.Require<Decision>().Data;
        var reply = result.Require<Reply>().Data;
        Assert.Equal(89.0, decision.Amount);
        Assert.Equal(decision.Amount, reply.Amount);
        Assert.Equal("ORD-1042", reply.OrderId);
        Assert.Contains("$89.00", reply.Text);
        Assert.DoesNotContain("$999.00", reply.Text);

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "traces.db");
            var store = new SqliteTraceStore(path);
            store.Save(new RunTrace { Id = "run:wal", Flow = "f" });
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            var mode = Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
            Assert.Equal("wal", mode.ToLowerInvariant());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
