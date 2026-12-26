using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Reactifact;
using Reactifact.AI;
using Reactifact.Mcp;
using Reactifact.Mcp.AspNetCore;

namespace Reactifact.Tests;

public class McpAspNetCoreTests
{
    private static LLMTool EchoTool() => new()
    {
        Name = "echo",
        Description = "Echo payload.",
        ParametersSchema = """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""",
        Handler = (argumentsJson, _, _) =>
        {
            using var document = JsonDocument.Parse(argumentsJson);
            return ValueTask.FromResult<object?>(
                "echo:" + document.RootElement.GetProperty("text").GetString());
        },
    };

    [Fact]
    public async Task MapMcp_Handles_Initialize_List_And_Call_Over_Http()
    {
        var store = new InMemoryTraceStore();
        var server = new McpServer(
            [EchoTool()],
            name: "http-test",
            tracing: new McpTraceConfig
            {
                TraceStore = store,
                ContextFactory = _ => new McpTraceContext
                {
                    Scope = "mcp-http",
                    SessionId = "mcp:http",
                },
            });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapMcp(server, options =>
        {
            options.Path = "/mcp";
            options.RequireAuthorization = false;
        });
        await web.StartAsync();
        await using var _ = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        await using var client = await McpClient.ConnectHttpAsync(new Uri(web.Urls.First() + "/mcp"));
        var tools = await client.ToolsAsync();
        var echo = Assert.Single(tools);
        Assert.Equal("echo", echo.Name);

        var result = await client.CallToolAsync("echo", """{"text":"hi"}""");
        Assert.Equal("echo:hi", result.Text);
        Assert.False(result.IsError);

        var notification = await http.PostAsync(
            "/mcp",
            new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, notification.StatusCode);

        var trace = Assert.Single(store.List());
        Assert.Equal("mcp-http", trace.Scope);
        Assert.Equal("http", trace.Metadata["mcp_transport"]);
        Assert.Equal("echo", trace.Metadata["mcp_tool"]);
        Assert.False(string.IsNullOrEmpty(trace.Metadata["mcp_request_id"]));
        Assert.Equal("http-test", server.Name);
    }

    [Fact]
    public async Task MapMcp_Enforces_Body_Limit_And_Reports_JsonRpc_Errors()
    {
        var server = new McpServer([EchoTool()]);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var web = builder.Build();
        web.MapMcp(server, options =>
        {
            options.RequireAuthorization = false;
            options.MaxRequestBodyBytes = 100;
        });
        await web.StartAsync();
        await using var _ = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var tooLarge = await http.PostAsync(
            "/mcp",
            new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"params\":{\"pad\":\"" +
                              new string('x', 200) + "\"}}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);

        var empty = await http.PostAsync("/mcp", new StringContent("", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var unknown = await http.PostAsync(
            "/mcp",
            new StringContent("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"missing"}}""",
                Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        using var document = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal(-32602, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void MapMcp_RequireAuthorization_True_Without_Services_Throws()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var web = builder.Build();
        var server = new McpServer([EchoTool()]);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            web.MapMcp(server, options => options.RequireAuthorization = true));
        Assert.Contains("AddAuthorization", ex.Message);
    }
}
