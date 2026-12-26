using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.ChatMcp;
using Reactifact.Mcp;

namespace Reactifact.Tests;

public class ChatMcpExampleTests
{
    private static StringContent Json(string json) =>
        new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task ChatMcp_Cli_Demo_Runs()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exit = await ChatMcpExample.RunAsync([], output, error);

        Assert.Equal(0, exit);
        Assert.Contains("Catalog match — tea", output.ToString());
        Assert.Contains("mcp search:", output.ToString());
        Assert.Contains("mcp unknown item:", output.ToString());
        Assert.Contains("traces: total=", output.ToString());
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void Catalog_Searches_In_Order_And_Unknown_Item_Is_Null()
    {
        Assert.Equal("tea", Catalog.Default.Search("tea")[0].Id);
        Assert.Single(Catalog.Default.Search("green"));
        Assert.NotNull(Catalog.Default.Get(" KETTLE "));
        Assert.Null(Catalog.Default.Get("missing"));
        Assert.Empty(Catalog.Default.Search("  "));
    }

    [Fact]
    public async Task ChatMcp_Web_Chat_And_Mcp_Share_One_Store_With_Separate_Dashboards()
    {
        var shared = new InMemoryTraceStore();
        await using var web = ChatMcpExample.BuildWebApplication(
            url: "http://127.0.0.1:0",
            traceStore: shared);
        await web.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var chatResponse = await http.PostAsync(
            "/api/chat",
            Json("""{"message":"tea","session_id":"demo"}"""));
        Assert.Equal(HttpStatusCode.OK, chatResponse.StatusCode);
        using (var document = JsonDocument.Parse(await chatResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal("demo", document.RootElement.GetProperty("sessionId").GetString());
            Assert.Contains("Catalog match — tea", document.RootElement.GetProperty("reply").GetString());
            Assert.False(document.RootElement.GetProperty("waiting").GetBoolean());
            Assert.Equal("chat", document.RootElement.GetProperty("data").GetProperty("scope").GetString());
        }

        var stream = await http.PostAsync(
            "/api/chat/stream",
            Json("""{"message":"mug","session_id":"stream-demo"}"""));
        Assert.Equal(HttpStatusCode.OK, stream.StatusCode);
        var streamBody = await stream.Content.ReadAsStringAsync();
        Assert.Contains("event: session", streamBody);
        Assert.Contains("event: message", streamBody);
        Assert.Contains("Catalog match — mug", streamBody);

        await using var client = await McpClient.ConnectHttpAsync(new Uri(web.Urls.First() + "/mcp"));
        var tools = await client.ToolsAsync();
        Assert.Equal(2, tools.Count);
        Assert.Contains(tools, tool => tool.Name == "search_catalog");
        Assert.Contains(tools, tool => tool.Name == "get_catalog_item");
        var found = await client.CallToolAsync("search_catalog", """{"query":"tea"}""");
        Assert.False(found.IsError);
        Assert.Contains("tea: Green tea, loose leaf, 100 g", found.Text);
        var missing = await client.CallToolAsync("get_catalog_item", """{"item_id":"missing"}""");
        Assert.False(missing.IsError);
        Assert.Contains("unknown item: missing", missing.Text);

        var all = shared.List();
        Assert.Equal(4, all.Count);
        var chatTraces = new ScopedTraceStore(shared, ChatMcpExample.ChatScope).List();
        var mcpTraces = new ScopedTraceStore(shared, ChatMcpExample.McpScope).List();
        Assert.Equal(2, chatTraces.Count);
        Assert.Equal(2, mcpTraces.Count);
        Assert.Contains(mcpTraces, trace => trace.Flow == "mcp" && trace.Scope == "mcp");
        Assert.Contains(mcpTraces, trace => trace.Outcome == RunOutcome.Error &&
                                           trace.Metadata["mcp_tool"] == "get_catalog_item");
        Assert.Contains(mcpTraces, trace => trace.Outcome == RunOutcome.Completed &&
                                           trace.Metadata["mcp_tool"] == "search_catalog");

        using (var chatUi = JsonDocument.Parse(await http.GetStringAsync("/dashboards/chat/api/ui/traces")))
        {
            var items = chatUi.RootElement.GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Contains(items.EnumerateArray(), item =>
                item.GetProperty("fields").GetProperty("Question").GetString() == "tea" &&
                item.GetProperty("fields").GetProperty("Reply").GetString()!.Contains("Catalog match — tea"));
            Assert.Contains(items.EnumerateArray(), item =>
                item.GetProperty("fields").GetProperty("Question").GetString() == "mug" &&
                item.GetProperty("fields").GetProperty("Reply").GetString()!.Contains("Catalog match — mug"));
        }
        using (var mcpUi = JsonDocument.Parse(await http.GetStringAsync("/dashboards/mcp/api/ui/traces")))
        {
            var items = mcpUi.RootElement.GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Contains(items.EnumerateArray(), item =>
                item.GetProperty("fields").GetProperty("MCP tool").GetString() == "search_catalog");
            Assert.Contains(items.EnumerateArray(), item =>
                item.GetProperty("fields").GetProperty("MCP tool").GetString() == "get_catalog_item");
        }

        var home = await http.GetStringAsync("/");
        Assert.Contains("/dashboards/chat/traces", home);
        Assert.Contains("/dashboards/mcp/traces", home);
        Assert.Contains("/mcp", home);
        Assert.Contains("\"ok\":true", await http.GetStringAsync("/api/health"));
    }

    [Fact]
    public void ClassifyError_Marks_Only_Json_Error_Payloads()
    {
        Assert.Equal("unknown item: x", ChatMcpExample.ClassifyError("""{"error":"unknown item: x"}"""));
        Assert.Null(ChatMcpExample.ClassifyError("""{"matches":[]}"""));
        Assert.Null(ChatMcpExample.ClassifyError("not json"));
        Assert.Null(ChatMcpExample.ClassifyError(null));
    }
}
