using System.Text.Json;
using Reactifact.AI;

namespace Reactifact.Mcp;

/// <summary>
/// Long-lived MCP client wrapper over a JSON-RPC transport: lazy/refreshable
/// <see cref="LLMTool"/> wrappers plus resources and prompts methods.
/// </summary>
public sealed class McpClient : IAsyncDisposable
{
    private const string ClientName = "reactifact-dotnet";
    private const string ProtocolVersion = "2025-03-26";
    private IMcpTransport _transport;
    private IReadOnlyList<LLMTool> _tools = [];
    private bool _initialized;
    private bool _disposed;

    /// <summary>Creates a client over an MCP transport.</summary>
    /// <param name="transport">JSON-RPC transport.</param>
    /// <param name="prefix">Optional local tool-name prefix.</param>
    public McpClient(IMcpTransport transport, string prefix = "")
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        Prefix = prefix ?? "";
    }

    /// <summary>Optional local tool-name prefix (remote names remain unchanged).</summary>
    public string Prefix { get; }

    /// <summary>Cached tools; the first access fetches, <paramref name="refresh"/> re-lists.</summary>
    public async ValueTask<IReadOnlyList<LLMTool>> ToolsAsync(
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        if (refresh || _tools.Count == 0)
        {
            return await RefreshToolsAsync(cancellationToken).ConfigureAwait(false);
        }
        return _tools;
    }

    /// <summary>Re-lists server tools and replaces the cache.</summary>
    public async ValueTask<IReadOnlyList<LLMTool>> RefreshToolsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var result = await _transport.SendRequestAsync("tools/list", null, cancellationToken).ConfigureAwait(false);
        var list = new List<LLMTool>();
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
        {
            foreach (var tool in tools.EnumerateArray())
            {
                if (tool.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var remoteName = tool.TryGetProperty("name", out var nameElement) &&
                                 nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString() ?? ""
                    : "";
                if (string.IsNullOrWhiteSpace(remoteName))
                {
                    continue;
                }
                var description = tool.TryGetProperty("description", out var desc) &&
                                  desc.ValueKind == JsonValueKind.String
                    ? desc.GetString() ?? remoteName
                    : remoteName;
                var schema = tool.TryGetProperty("inputSchema", out var schemaElement)
                    ? schemaElement.GetRawText()
                    : "{\"type\":\"object\",\"properties\":{}}";
                var destructive = tool.TryGetProperty("annotations", out var annotations) &&
                                  annotations.ValueKind == JsonValueKind.Object &&
                                  annotations.TryGetProperty("destructiveHint", out var hint) &&
                                  hint.ValueKind == JsonValueKind.True;
                var localName = Prefix + remoteName;
                var remote = remoteName;
                list.Add(new LLMTool
                {
                    Name = localName,
                    Description = description,
                    ParametersSchema = schema,
                    Destructive = destructive,
                    Handler = async (argumentsJson, _, ct) =>
                    {
                        var result = await CallToolAsync(remote, argumentsJson, ct).ConfigureAwait(false);
                        if (result.IsError)
                        {
                            throw new InvalidOperationException(
                                string.IsNullOrWhiteSpace(result.Text) ? "MCP tool call failed" : result.Text);
                        }
                        return result.Text;
                    },
                });
            }
        }
        _tools = list;
        return _tools;
    }

    /// <summary>Alias for <see cref="RefreshToolsAsync"/>.</summary>
    public ValueTask<IReadOnlyList<LLMTool>> RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshToolsAsync(cancellationToken);

    /// <summary>Swaps in a reconnected transport, clears cached tools and optionally refreshes them.</summary>
    public async ValueTask<IReadOnlyList<LLMTool>> AttachAsync(
        IMcpTransport transport,
        bool refresh = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
        _tools = [];
        _initialized = false;
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return refresh ? await RefreshToolsAsync(cancellationToken).ConfigureAwait(false) : [];
    }

    /// <summary>Calls a remote tool by its server-side name.</summary>
    public async ValueTask<McpToolResult> CallToolAsync(
        string name,
        string argumentsJson = "{}",
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        using var argumentsDocument = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = name,
            ["arguments"] = argumentsDocument.RootElement.Clone(),
        }, Reactifact.JsonDefaults.Options);
        var result = await _transport.SendRequestAsync("tools/call", parameters, cancellationToken)
            .ConfigureAwait(false);
        var texts = new List<string>();
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    block.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
                    type.GetString() == "text" &&
                    block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    texts.Add(text.GetString() ?? "");
                }
            }
        }
        var isError = result.ValueKind == JsonValueKind.Object &&
                      result.TryGetProperty("isError", out var errorFlag) &&
                      errorFlag.ValueKind == JsonValueKind.True;
        JsonElement? data = result.ValueKind == JsonValueKind.Object &&
                            result.TryGetProperty("structuredContent", out var structured) &&
                            structured.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            ? structured.Clone()
            : null;
        return new McpToolResult(string.Join("\n", texts), isError, data);
    }

    /// <summary>Lists resources exposed by the server.</summary>
    public async ValueTask<JsonElement> ListResourcesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await _transport.SendRequestAsync("resources/list", null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lists resource templates exposed by the server.</summary>
    public async ValueTask<JsonElement> ListResourceTemplatesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await _transport.SendRequestAsync("resources/templates/list", null, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Reads a resource by URI.</summary>
    public async ValueTask<JsonElement> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["uri"] = uri },
            Reactifact.JsonDefaults.Options);
        return await _transport.SendRequestAsync("resources/read", parameters, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Lists prompts exposed by the server.</summary>
    public async ValueTask<JsonElement> ListPromptsAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return await _transport.SendRequestAsync("prompts/list", null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches a prompt by name with optional string arguments.</summary>
    public async ValueTask<JsonElement> GetPromptAsync(
        string name,
        IReadOnlyDictionary<string, string>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = name,
            ["arguments"] = arguments ?? new Dictionary<string, string>(),
        }, Reactifact.JsonDefaults.Options);
        return await _transport.SendRequestAsync("prompts/get", parameters, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Connects to an MCP server over streamable HTTP and initializes the session.</summary>
    public static async ValueTask<McpClient> ConnectHttpAsync(
        Uri url,
        IReadOnlyDictionary<string, string>? headers = null,
        string prefix = "",
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        var transport = new McpHttpTransport(url, httpClient, headers);
        var client = new McpClient(transport, prefix);
        await client.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        return client;
    }

    /// <summary>Starts an MCP server over stdio and initializes the session.</summary>
    public static async ValueTask<McpClient> ConnectStdioAsync(
        string command,
        IEnumerable<string>? args = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        string prefix = "",
        CancellationToken cancellationToken = default,
        TimeSpan? requestTimeout = null)
    {
        var transport = McpStdioTransport.Start(command, args, environment, requestTimeout);
        var client = new McpClient(transport, prefix);
        try
        {
            await client.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
        {
            return;
        }
        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new Dictionary<string, object?>(),
            ["clientInfo"] = new Dictionary<string, object?>
            {
                ["name"] = ClientName,
                ["version"] = typeof(McpClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            },
        }, Reactifact.JsonDefaults.Options);
        await _transport.SendRequestAsync("initialize", parameters, cancellationToken).ConfigureAwait(false);
        await _transport.SendNotificationAsync("notifications/initialized", null, cancellationToken)
            .ConfigureAwait(false);
        _initialized = true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
