using Reactifact;
using Reactifact.KnowledgeFormats;

namespace Reactifact.Tests;

public class KnowledgeFormatsExampleTests
{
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
