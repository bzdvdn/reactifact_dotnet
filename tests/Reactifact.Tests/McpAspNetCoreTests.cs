using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reactifact;
using Reactifact.AI;
using Reactifact.Mcp;
using Reactifact.Mcp.AspNetCore;

namespace Reactifact.Tests;

public class McpAspNetCoreTests
{
    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Header";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var values) ||
                string.IsNullOrWhiteSpace(values.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, values.ToString())], SchemeName);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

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
        await using var hostScope = web;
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
        await using var hostScope = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        http.DefaultRequestHeaders.ConnectionClose = true;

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

    [Fact]
    public async Task MapMcp_Auto_Requires_Authorization_When_Auth_Services_Are_Registered()
    {
        var server = new McpServer([EchoTool()]);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(
                HeaderAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapMcp(server, options => options.Path = "/mcp");
        await web.StartAsync();
        await using var hostScope = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };
        const string body = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

        var anonymous = await http.PostAsync(
            "/mcp",
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var authorizedRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        authorizedRequest.Headers.Add("X-Test-User", "ada");
        var authorized = await http.SendAsync(authorizedRequest);
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        using var document = JsonDocument.Parse(await authorized.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task MapMcp_Explicit_OptOut_Allows_Anonymous_Even_With_Auth_Services()
    {
        var server = new McpServer([EchoTool()]);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(HeaderAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>(
                HeaderAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.MapMcp(server, options =>
        {
            options.Path = "/mcp";
            options.RequireAuthorization = false;
        });
        await web.StartAsync();
        await using var hostScope = web;
        using var http = new HttpClient { BaseAddress = new Uri(web.Urls.First()) };

        var anonymous = await http.PostAsync(
            "/mcp",
            new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""",
                Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
    }
}
