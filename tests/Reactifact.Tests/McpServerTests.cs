using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.Mcp;

namespace Reactifact.Tests;

public class McpServerTests
{
    public sealed record Note(string Text);

    private static McpServer BuildServer(out Context context)
    {
        context = new Context();
        context.Create(new Note("first"), "note:1");
        context.Create(new Note("second"), "note:2");
        var add = new LLMTool
        {
            Name = "add",
            Description = "Add integers.",
            ParametersSchema = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"},\"b\":{\"type\":\"integer\"}},\"required\":[\"a\",\"b\"]}",
            Handler = (argumentsJson, _, _) =>
            {
                using var document = JsonDocument.Parse(argumentsJson);
                var a = document.RootElement.GetProperty("a").GetInt32();
                var b = document.RootElement.GetProperty("b").GetInt32();
                return ValueTask.FromResult<object?>(a + b);
            },
        };
        var fail = new LLMTool
        {
            Name = "fail",
            Destructive = true,
            Handler = (_, _, _) => throw new InvalidOperationException("deliberately broken"),
        };
        return new McpServer([add, fail], context, name: "test-server", instructions: "Use tools.");
    }

    private static async Task<JsonElement> RequestAsync(McpServer server, string json)
    {
        var response = await server.HandleJsonAsync(json);
        Assert.NotNull(response);
        using var document = JsonDocument.Parse(response!);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Mcp_Server_Handles_Initialize_Tools_And_Tool_Calls()
    {
        var server = BuildServer(out _);
        var init = await RequestAsync(server, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}");
        Assert.Equal("test-server", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal("Use tools.", init.GetProperty("result").GetProperty("instructions").GetString());
        Assert.Null(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"));

        var listed = await RequestAsync(server, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        var tools = listed.GetProperty("result").GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.Equal("add", tools[0].GetProperty("name").GetString());
        Assert.Equal("integer", tools[0].GetProperty("inputSchema").GetProperty("properties").GetProperty("a").GetProperty("type").GetString());
        Assert.True(tools[1].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());

        var called = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"add\",\"arguments\":{\"a\":2,\"b\":3}}}");
        Assert.False(called.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal("5", called.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());

        var failed = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"fail\",\"arguments\":{}}}");
        Assert.True(failed.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("deliberately broken",
            failed.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());

        var unknown = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"missing\"}}");
        Assert.Equal(-32602, unknown.GetProperty("error").GetProperty("code").GetInt32());
        var method = await RequestAsync(server, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"nope\"}");
        Assert.Equal(-32601, method.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Mcp_Server_Exposes_Context_Resources_And_Stdio_Line_Protocol()
    {
        var server = BuildServer(out var context);
        var templates = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"resources/templates/list\"}");
        var templateUris = templates.GetProperty("result").GetProperty("resourceTemplates").EnumerateArray()
            .Select(item => item.GetProperty("uriTemplate").GetString()).ToArray();
        Assert.Contains("context://artifacts/{artifact_type}", templateUris);
        Assert.Contains("context://artifact/{artifact_id}", templateUris);

        var list = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"resources/read\",\"params\":{\"uri\":\"context://artifacts/Note\"}}");
        var body = list.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;
        using (var document = JsonDocument.Parse(body))
        {
            Assert.Equal(2, document.RootElement.GetArrayLength());
            Assert.Equal("second", document.RootElement[0].GetProperty("data").GetProperty("text").GetString());
        }
        var one = await RequestAsync(server,
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"resources/read\",\"params\":{\"uri\":\"context://artifact/" +
            Uri.EscapeDataString("note:1") + "\"}}");
        Assert.Contains("first", one.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString());
        Assert.NotNull(context.Get("note:1"));

        using var input = new StringReader(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n");
        using var output = new StringWriter();
        await server.ServeStdioAsync(input, output);
        Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("\"result\"", output.ToString());
    }
}
