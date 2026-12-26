using Reactifact;
using Reactifact.KnowledgeFormats;

namespace Reactifact.Tests;

public class KnowledgeFormatsExampleTests
{
    [Fact]
    public async Task Formats_Web_Serves_Knowledge_Status_Jobs_And_Query()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kformats-web-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var web = KnowledgeFormatsWeb.BuildWebApplication(
                dataDir: directory,
                url: "http://127.0.0.1:0",
                ingest: true);
            await web.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

            var page = await http.GetStringAsync("/");
            Assert.Contains("knowledge", page, StringComparison.OrdinalIgnoreCase);
            using (var status = System.Text.Json.JsonDocument.Parse(
                       await http.GetStringAsync("/knowledge/api/knowledge/status")))
            {
                var root = status.RootElement;
                Assert.Equal("SqliteIndex", root.GetProperty("index").GetProperty("type").GetString());
                Assert.True(root.GetProperty("index").GetProperty("count").GetInt32() > 0);
                var source = Assert.Single(root.GetProperty("sources").EnumerateArray(),
                    item => item.GetProperty("source_id").GetString() == "formats");
                Assert.True(source.GetProperty("last_run").GetProperty("ok").GetBoolean());
            }
            using (var jobs = System.Text.Json.JsonDocument.Parse(
                       await http.GetStringAsync("/knowledge/api/knowledge/jobs")))
            {
                Assert.Equal(System.Text.Json.JsonValueKind.Array, jobs.RootElement.ValueKind);
                Assert.True(jobs.RootElement.GetArrayLength() >= 1);
            }
            using (var query = System.Text.Json.JsonDocument.Parse(
                       await http.GetStringAsync("/api/query?q=gpu&top_k=3&hybrid=true")))
            {
                var root = query.RootElement;
                Assert.Equal("gpu", root.GetProperty("query").GetString());
                Assert.True(root.GetProperty("hits").GetArrayLength() > 0);
                var first = root.GetProperty("hits")[0];
                Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("uri").GetString()));
                Assert.True(first.GetProperty("score").GetDouble() > 0);
            }
            using (var empty = System.Text.Json.JsonDocument.Parse(
                       await http.GetStringAsync("/api/query?q=")))
            {
                Assert.Equal(0, empty.RootElement.GetProperty("hits").GetArrayLength());
            }
            Assert.Contains("\"ok\":true", await http.GetStringAsync("/api/health"));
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
    public async Task Formats_Example_Ingests_Eight_Formats_Through_Job_Ledger_And_Queries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "reactifact-kformats-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await KnowledgeFormatsExample.RunAsync([$"--data={directory}"], output, error);
            Assert.Equal(0, code);
            Assert.Equal("", error.ToString());
            var text = output.ToString();
            Assert.Contains("docs=8", text);
            Assert.Contains("archive: 8 documents", text);
            Assert.Contains("ok", text);
            Assert.Contains("costs.csv", text);
            Assert.Contains("handbook.md", text);

            using var jsonOutput = new StringWriter();
            var jsonCode = await KnowledgeFormatsExample.RunAsync(
                [$"--data={directory}", "--json"], jsonOutput, error);
            Assert.Equal(0, jsonCode);
            using var document = System.Text.Json.JsonDocument.Parse(jsonOutput.ToString());
            var root = document.RootElement;
            Assert.Equal("ok", root.GetProperty("status").GetString());
            Assert.Equal(8, root.GetProperty("documents_ingested").GetInt32());
            Assert.True(root.GetProperty("hits").GetArrayLength() > 0);
            Assert.True(root.GetProperty("jobs").GetArrayLength() >= 1);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
