using System.Net;
using System.Text;
using System.Text.Json;
using Reactifact;
using Reactifact.AI;
using Reactifact.Mcp;

namespace Reactifact.Tests;

public class McpClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests)
            {
                Requests.Add(request);
                Bodies.Add(body);
            }
            return respond(request, body);
        }
    }

    private static HttpResponseMessage Json(object payload, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage Response(long id, object result, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = Json(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        }, status);
        response.Headers.TryAddWithoutValidation("Mcp-Session-Id", "sess-1");
        return response;
    }

    [Fact]
    public async Task Mcp_Http_Client_Initializes_Caches_Refreshes_And_Calls_Tools()
    {
        var toolListCalls = 0;
        var handler = new StubHandler((request, body) =>
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString();
            if (method == "notifications/initialized")
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            var id = root.GetProperty("id").GetInt64();
            return method switch
            {
                "initialize" => Response(id, new Dictionary<string, object?>
                {
                    ["protocolVersion"] = "2025-03-26",
                    ["capabilities"] = new Dictionary<string, object?>(),
                    ["serverInfo"] = new Dictionary<string, object?> { ["name"] = "test-server" },
                }),
                "tools/list" => Response(id, new Dictionary<string, object?>
                {
                    ["tools"] = (++toolListCalls) == 1
                        ? new object[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["name"] = "add",
                                ["description"] = "Add two numbers.",
                                ["inputSchema"] = new Dictionary<string, object?>
                                {
                                    ["type"] = "object",
                                    ["properties"] = new Dictionary<string, object?>
                                    {
                                        ["a"] = new Dictionary<string, object?> { ["type"] = "integer" },
                                        ["b"] = new Dictionary<string, object?> { ["type"] = "integer" },
                                    },
                                    ["required"] = new[] { "a", "b" },
                                },
                            },
                        }
                        : new object[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["name"] = "add",
                                ["description"] = "Add two numbers.",
                                ["inputSchema"] = new Dictionary<string, object?> { ["type"] = "object" },
                            },
                            new Dictionary<string, object?>
                            {
                                ["name"] = "delete",
                                ["description"] = "Delete something.",
                                ["inputSchema"] = new Dictionary<string, object?> { ["type"] = "object" },
                                ["annotations"] = new Dictionary<string, object?> { ["destructiveHint"] = true },
                            },
                        },
                }),
                "tools/call" => Response(id, new Dictionary<string, object?>
                {
                    ["content"] = new[]
                    {
                        new Dictionary<string, object?> { ["type"] = "text", ["text"] = "5" },
                    },
                    ["structuredContent"] = new Dictionary<string, object?> { ["sum"] = 5 },
                    ["isError"] = root.GetProperty("params").GetProperty("name").GetString() == "bad",
                }),
                "resources/list" => Response(id, new Dictionary<string, object?>
                {
                    ["resources"] = new[] { new Dictionary<string, object?> { ["uri"] = "context://artifacts/Answer" } },
                }),
                "resources/templates/list" => Response(id, new Dictionary<string, object?>
                {
                    ["resourceTemplates"] = new[]
                    {
                        new Dictionary<string, object?> { ["uriTemplate"] = "context://artifact/{id}" },
                    },
                }),
                "resources/read" => Response(id, new Dictionary<string, object?>
                {
                    ["contents"] = new[]
                    {
                        new Dictionary<string, object?> { ["uri"] = "context://artifact/1", ["text"] = "{\"ok\":true}" },
                    },
                }),
                "prompts/list" => Response(id, new Dictionary<string, object?>
                {
                    ["prompts"] = new[] { new Dictionary<string, object?> { ["name"] = "greet" } },
                }),
                "prompts/get" => Response(id, new Dictionary<string, object?>
                {
                    ["messages"] = new[] { new Dictionary<string, object?> { ["role"] = "user" } },
                }),
                _ => Response(id, new Dictionary<string, object?>()),
            };
        });
        using var http = new HttpClient(handler);
        await using var client = await McpClient.ConnectHttpAsync(
            new Uri("https://mcp.test/mcp"),
            new Dictionary<string, string> { ["X-Api-Key"] = "secret" },
            prefix: "math.",
            httpClient: http);
        Assert.Equal("math.", client.Prefix);

        var tools = await client.ToolsAsync();

        var add = Assert.Single(tools);
        Assert.Equal("math.add", add.Name);
        Assert.Equal("Add two numbers.", add.Description);
        Assert.False(add.Destructive);
        Assert.Contains("\"required\"", add.ParametersSchema);
        var toolResult = await client.CallToolAsync("add", "{\"a\":2,\"b\":3}");
        Assert.Equal("5", toolResult.Text);
        Assert.False(toolResult.IsError);
        Assert.Equal(5, toolResult.Data!.Value.GetProperty("sum").GetInt32());
        var handlerResult = await add.Handler(
            "{\"a\":2,\"b\":3}",
            new ToolInvocationContext(new RuntimeResources(), "call-1"),
            default);
        Assert.Equal("5", handlerResult);
        Assert.True((await client.CallToolAsync("bad")).IsError);

        var refreshed = await client.ToolsAsync(refresh: true);
        Assert.Equal(2, refreshed.Count);
        Assert.True(refreshed.Single(tool => tool.Name == "math.delete").Destructive);

        using (var resources = JsonDocument.Parse((await client.ListResourcesAsync()).GetRawText()))
        {
            Assert.Equal("context://artifacts/Answer",
                resources.RootElement.GetProperty("resources")[0].GetProperty("uri").GetString());
        }
        Assert.Equal("context://artifact/{id}",
            (await client.ListResourceTemplatesAsync()).GetProperty("resourceTemplates")[0]
                .GetProperty("uriTemplate").GetString());
        Assert.Equal("{\"ok\":true}",
            (await client.ReadResourceAsync("context://artifact/1")).GetProperty("contents")[0]
                .GetProperty("text").GetString());
        Assert.Equal("greet",
            (await client.ListPromptsAsync()).GetProperty("prompts")[0].GetProperty("name").GetString());
        Assert.Equal("user",
            (await client.GetPromptAsync("greet", new Dictionary<string, string> { ["name"] = "Ada" }))
                .GetProperty("messages")[0].GetProperty("role").GetString());

        Assert.Contains(handler.Requests, request =>
            request.Headers.TryGetValues("X-Api-Key", out var values) && values.Single() == "secret");
        Assert.Contains(handler.Requests.Skip(1), request =>
            request.Headers.TryGetValues("Mcp-Session-Id", out var values) && values.Single() == "sess-1");
        Assert.Contains(handler.Requests.Skip(1), request =>
            request.Headers.TryGetValues("MCP-Protocol-Version", out var values) && values.Single() == "2025-03-26");
        var notification = handler.Bodies.Select(body => JsonDocument.Parse(body)).First(doc =>
            doc.RootElement.TryGetProperty("method", out var method) && method.GetString() == "notifications/initialized");
        Assert.False(notification.RootElement.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Mcp_Http_Client_Parses_Sse_Responses_And_Reports_JsonRpc_Errors()
    {
        var handler = new StubHandler((_, body) =>
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString();
            if (method == "notifications/initialized")
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            var id = root.GetProperty("id").GetInt64();
            if (method == "resources/read")
            {
                var sse =
                    $"event: message\ndata: {{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"contents\":[]}}}}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
                };
            }
            if (method == "tools/list")
            {
                return Json(new Dictionary<string, object?>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["error"] = new Dictionary<string, object?> { ["code"] = -32601, ["message"] = "not supported" },
                });
            }
            return Response(id, new Dictionary<string, object?>());
        });
        using var http = new HttpClient(handler);
        await using var client = await McpClient.ConnectHttpAsync(
            new Uri("https://mcp.test/mcp"), httpClient: http);

        var error = await Assert.ThrowsAsync<McpException>(() => client.ToolsAsync().AsTask());
        Assert.Equal(-32601, error.Code);
        Assert.Contains("not supported", error.Message);

        var read = await client.ReadResourceAsync("context://anything");
        Assert.Equal(JsonValueKind.Array, read.GetProperty("contents").ValueKind);
    }
}
