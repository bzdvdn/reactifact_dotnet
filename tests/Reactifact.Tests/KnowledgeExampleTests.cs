using Reactifact;
using Reactifact.Knowledge;
using Reactifact.KnowledgeExample;

namespace Reactifact.Tests;

public class KnowledgeExampleTests
{
    private static KnowledgeBackend TempBackend(string directory) =>
        KnowledgeBackend.Build(
            docs: Path.Combine(directory, "docs"),
            dataDir: Path.Combine(directory, "data"),
            skills: Path.Combine(directory, "skills"));

    private static string CopyExampleCorpus()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        CopyDirectory(KnowledgeBackend.DefaultDocsDir(), Path.Combine(directory, "docs"));
        CopyDirectory(KnowledgeBackend.DefaultSkillsDir(), Path.Combine(directory, "skills"));
        return directory;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [Fact]
    public async Task Flagship_Question_Computes_Gpu_Total_And_Answers_With_Sources()
    {
        var directory = CopyExampleCorpus();
        try
        {
            var backend = TempBackend(directory);
            await backend.EnsureReadyAsync();
            var app = KnowledgeAssistant.BuildApplication(provider: null, backend);
            var result = await app.RunAsync(new UserQuery("how much does gpu cost in total?", "demo"));

            var calculation = Assert.Single(result.Context.List<Calculation>());
            Assert.Equal(3580, calculation.Data.Value, 3);
            Assert.Equal("gpu cost usd", calculation.Data.Column);
            Assert.Equal(4, calculation.Data.Rows);
            var answer = Assert.Single(result.Context.List<Answer>());
            Assert.Contains("3580", answer.Data.Text);
            Assert.Contains("costs:gpu_usage.csv", answer.Data.Sources);
            Assert.Equal(answer.Data.Sources.Count, answer.Data.Sources.Distinct(StringComparer.Ordinal).Count());
            Assert.NotEmpty(result.Context.List<Evidence>());
            Assert.NotEmpty(result.Context.List<Claim>());
            Assert.Equal("answered", Assert.Single(result.Context.List<ResearchTurn>()).Data.Status);
            Assert.Equal(answer.Data.Text, KnowledgeAssistant.TerminalReply(result));
            var state = Assert.IsType<Dictionary<string, object?>>(KnowledgeAssistant.State(result));
            Assert.Contains("3580", state["reply"]!.ToString());
            var calculations = Assert.IsType<Dictionary<string, object?>[]>(state["calculations"]);
            Assert.Single(calculations);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Greeting_And_Direct_Questions_Do_Not_Research()
    {
        var directory = CopyExampleCorpus();
        try
        {
            var backend = TempBackend(directory);
            var app = KnowledgeAssistant.BuildApplication(provider: null, backend);
            var greeting = await app.RunAsync(new UserQuery("hello there", "s1"));
            var reply = Assert.Single(greeting.Context.List<ChatReply>());
            Assert.Equal("greeting", reply.Data.Kind);
            Assert.Equal(KnowledgeCommon.GreetingText, reply.Data.Text);
            Assert.Empty(greeting.Context.List<ResearchTurn>());
            Assert.Equal(reply.Data.Text, KnowledgeAssistant.TerminalReply(greeting));

            var direct = await app.RunAsync(new UserQuery("Nice weather today", "s1"));
            var directReply = Assert.Single(direct.Context.List<ChatReply>());
            Assert.Equal("direct", directReply.Data.Kind);
            Assert.Equal("This question doesn't require consulting the documentation.", directReply.Data.Text);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Offline_Retrieval_Eval_Passes_Recall_Threshold()
    {
        var output = new StringWriter();
        var ok = await KnowledgeEvalDemo.RunAsync(output);
        Assert.True(ok);
        var text = output.ToString();
        Assert.Contains("dense:", text);
        Assert.Contains("hybrid:", text);
        Assert.Contains("recall=1.000", text);
    }
}

public class KnowledgeWebTests
{
    private static string CopyCorpus()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kweb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Copy(KnowledgeBackend.DefaultDocsDir(), Path.Combine(directory, "docs"));
        Copy(KnowledgeBackend.DefaultSkillsDir(), Path.Combine(directory, "skills"));
        return directory;
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [Fact]
    public async Task Web_Streams_Answers_Shows_Traces_And_Knowledge_Status()
    {
        var directory = CopyCorpus();
        try
        {
            await using var web = KnowledgeServer.BuildWebApplication(
                url: "http://127.0.0.1:0",
                docs: Path.Combine(directory, "docs"),
                dataDir: Path.Combine(directory, "data"),
                detectEnvironment: false);
            await web.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

            Assert.Contains("Knowledge AI", await client.GetStringAsync("/"));
            Assert.Contains("Knowledge", await client.GetStringAsync("/knowledge/"));
            Assert.Equal("[]", await client.GetStringAsync("/knowledge/api/knowledge/jobs"));
            using (var status = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/knowledge/api/knowledge/status")))
            {
                var root = status.RootElement;
                Assert.Equal("SqliteIndex", root.GetProperty("index").GetProperty("type").GetString());
                Assert.True(root.GetProperty("index").GetProperty("count").GetInt32() > 0);
                var source = Assert.Single(root.GetProperty("sources").EnumerateArray(),
                    item => item.GetProperty("source_id").GetString() == "knowledge");
                Assert.True(source.GetProperty("last_run").GetProperty("ok").GetBoolean());
                Assert.True(source.GetProperty("last_run").GetProperty("chunks").GetInt32() > 0);
            }
            using (var streamRequest = new HttpRequestMessage(HttpMethod.Post, "/api/chat/stream")
            {
                Content = new StringContent(
                    "{\"message\":\"how much does gpu cost in total?\",\"session_id\":\"web-1\"}",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            })
            {
                using var streamResponse = await client.SendAsync(streamRequest, HttpCompletionOption.ResponseHeadersRead);
                Assert.Equal(System.Net.HttpStatusCode.OK, streamResponse.StatusCode);
                var body = await streamResponse.Content.ReadAsStringAsync();
                Assert.Contains("event: session", body);
                Assert.Contains("event: message", body);
                Assert.Contains("3580", body);
                Assert.Contains("costs:gpu_usage.csv", body);
            }
            using (var history = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/runs/web-1")))
            {
                Assert.Contains(history.RootElement.GetProperty("messages").EnumerateArray(),
                    message => message.GetProperty("role").GetString() == "user");
                Assert.Contains(history.RootElement.GetProperty("messages").EnumerateArray(),
                    message => message.GetProperty("role").GetString() == "assistant");
            }
            using (var columns = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/ui/columns")))
            {
                var labels = columns.RootElement.GetProperty("items").EnumerateArray()
                    .Select(item => item.GetProperty("label").GetString() ?? "").ToArray();
                Assert.Equal(new[] { "Question", "Answer", "Sources" }, labels);
            }
            using (var traces = System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/api/ui/traces")))
            {
                var fields = traces.RootElement.GetProperty("items")[0].GetProperty("fields");
                Assert.Equal("how much does gpu cost in total?", fields.GetProperty("Question").GetString());
                Assert.Contains("costs:gpu_usage.csv", fields.GetProperty("Sources").GetString());
                Assert.Contains("3580", fields.GetProperty("Answer").GetString());
            }
            var tracesPage = await client.GetStringAsync("/traces");
            Assert.Contains("/traces/assets/app.css", tracesPage);
            Assert.Contains("/api/ui/traces", tracesPage);
            Assert.Contains("flowchart LR", await client.GetStringAsync("/contracts/mermaid"));
            Assert.Contains("\"ok\":true", await client.GetStringAsync("/api/health"));
            using var delete = await client.DeleteAsync("/api/runs/web-1");
            Assert.Equal(System.Net.HttpStatusCode.OK, delete.StatusCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
