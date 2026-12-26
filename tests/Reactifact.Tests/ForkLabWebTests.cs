using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact.ForkLabExample;
using ForkLab = Reactifact.ForkLabExample.ForkLabExample;

namespace Reactifact.Tests;

public class ForkLabWebTests
{
    private static string JsonEvent(string body, string eventName)
    {
        var marker = $"event: {eventName}\n";
        var start = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"missing event '{eventName}' in SSE body: {body}");
        var dataStart = start + marker.Length;
        Assert.StartsWith("data: ", body[dataStart..]);
        var end = body.IndexOf('\n', dataStart);
        return body[(dataStart + 6)..(end < 0 ? body.Length : end)];
    }

    [Fact]
    public async Task ForkLab_Web_Streams_Status_Result_With_Mermaid()
    {
        await using var web = ForkLabServer.BuildWebApplication(
            url: "http://127.0.0.1:0",
            detectEnvironment: false);
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        Assert.Contains("fork-lab", await http.GetStringAsync("/"));
        Assert.Contains("\"ok\":true", await http.GetStringAsync("/api/health"));

        var response = await http.PostAsync(
            "/api/ask/stream",
            new StringContent("""{"message":"Which design recovers the most thermal energy?"}""",
                Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("event: status", body);
        Assert.Contains("depth branch", body);
        Assert.Contains("breadth branch", body);
        Assert.Contains("merging branches", body);

        using var result = JsonDocument.Parse(JsonEvent(body, "result"));
        var root = result.RootElement;
        Assert.Contains("[depth]", root.GetProperty("answer").GetString());
        Assert.Equal(3, root.GetProperty("sources").GetArrayLength());
        Assert.Equal(1, root.GetProperty("splits").GetProperty("depth").GetInt32());
        Assert.Equal(3, root.GetProperty("splits").GetProperty("breadth").GetInt32());
        Assert.Equal(4, root.GetProperty("evidences").GetInt32());
        var mermaid = root.GetProperty("mermaid").GetString();
        Assert.NotNull(mermaid);
        Assert.Contains("flowchart LR", mermaid);
        Assert.Contains("supported_by", mermaid);

        var invalid = await http.PostAsync(
            "/api/ask/stream",
            new StringContent("""{"message":""}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task ForkLab_Cli_And_Json_Can_Include_Mermaid()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await ForkLab.RunAsync(["--mermaid"], output, error));
        Assert.Contains("flowchart LR", output.ToString());
        Assert.Contains("supported_by", output.ToString());

        var jsonOutput = new StringWriter();
        Assert.Equal(0, await ForkLab.RunAsync(["--mermaid", "--json"], jsonOutput, new StringWriter()));
        using var document = JsonDocument.Parse(jsonOutput.ToString());
        Assert.Contains("supported_by", document.RootElement.GetProperty("mermaid").GetString());
        Assert.Equal(4, document.RootElement.GetProperty("evidences").GetInt32());
    }
}
