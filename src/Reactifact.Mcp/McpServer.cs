using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Reactifact.AI;

namespace Reactifact.Mcp;

/// <summary>
/// MCP JSON-RPC protocol handler exposing Reactifact <see cref="LLMTool"/>s as
/// tools and an optional <see cref="Context"/> as read-only resources. Host it
/// behind HTTP, stdio or any other JSON-RPC transport.
/// </summary>
public sealed class McpServer
{
    private readonly IReadOnlyList<LLMTool> _tools;
    private readonly RuntimeResources _resources;
    private readonly JsonSerializerOptions _json = Reactifact.JsonDefaults.Options;
    private readonly McpTracer? _tracer;
    private string _protocolVersion = "2025-03-26";
    private string _clientName = "";
    private string _clientVersion = "";

    /// <summary>Creates an MCP server handler.</summary>
    /// <param name="tools">Tools exposed as MCP tools.</param>
    /// <param name="context">Optional context exposed as <c>context://</c> resources.</param>
    /// <param name="name">Server name (default <c>reactifact</c>).</param>
    /// <param name="instructions">Optional server instructions.</param>
    /// <param name="resources">Resources passed to tool handlers.</param>
    /// <param name="tracing">Optional standalone trace configuration for <c>tools/call</c> requests.</param>
    public McpServer(
        IEnumerable<LLMTool>? tools = null,
        Context? context = null,
        string name = "reactifact",
        string instructions = "",
        RuntimeResources? resources = null,
        McpTraceConfig? tracing = null)
    {
        _tools = tools?.ToArray() ?? [];
        Context = context;
        Name = string.IsNullOrWhiteSpace(name) ? "reactifact" : name;
        Instructions = instructions ?? "";
        _resources = resources ?? new RuntimeResources();
        var logger = _resources.LoggerFactory?.CreateLogger("Reactifact.Mcp");
        _tracer = tracing is null ? null : new McpTracer(tracing, logger);
    }

    /// <summary>Server name advertised during <c>initialize</c>.</summary>
    public string Name { get; }

    /// <summary>Instructions advertised during <c>initialize</c>.</summary>
    public string Instructions { get; }

    /// <summary>Optional context exposed as resources.</summary>
    public Context? Context { get; }

    /// <summary>Exposed tools.</summary>
    public IReadOnlyList<LLMTool> Tools => _tools;

    /// <summary>Handles one parsed JSON-RPC request or notification; returns null for notifications.</summary>
    public ValueTask<JsonElement?> HandleRequestAsync(
        JsonElement request,
        CancellationToken cancellationToken = default) =>
        HandleRequestAsync(request, requestInfo: null, cancellationToken);

    /// <summary>
    /// Handles one parsed JSON-RPC request with optional MCP transport/session
    /// metadata used by standalone call tracing.
    /// </summary>
    public async ValueTask<JsonElement?> HandleRequestAsync(
        JsonElement request,
        McpRequestInfo? requestInfo,
        CancellationToken cancellationToken = default)
    {
        if (request.ValueKind != JsonValueKind.Object)
        {
            return ErrorResponse(default, -32600, "invalid JSON-RPC request");
        }
        var hasId = request.TryGetProperty("id", out var id);
        var method = request.TryGetProperty("method", out var methodElement) &&
                     methodElement.ValueKind == JsonValueKind.String
            ? methodElement.GetString() ?? ""
            : "";
        if (method.Length == 0)
        {
            return hasId ? ErrorResponse(id, -32600, "method is required") : null;
        }
        if (!hasId)
        {
            return null; // notification, including notifications/initialized
        }
        var parameters = request.TryGetProperty("params", out var paramsElement)
            ? paramsElement
            : default;
        try
        {
            object? result = method switch
            {
                "initialize" => Initialize(parameters),
                "ping" => new Dictionary<string, object?>(),
                "tools/list" => ListTools(),
                "tools/call" => await CallToolAsync(parameters, requestInfo, cancellationToken).ConfigureAwait(false),
                "resources/list" => new Dictionary<string, object?> { ["resources"] = Array.Empty<object>() },
                "resources/templates/list" => ListResourceTemplates(),
                "resources/read" => ReadResource(parameters),
                "prompts/list" => new Dictionary<string, object?> { ["prompts"] = Array.Empty<object>() },
                "prompts/get" => throw new McpException("prompt not found", -32602),
                _ => throw new McpException($"method not found: {method}", -32601),
            };
            return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id.Clone(),
                ["result"] = result,
            }, _json);
        }
        catch (McpException ex)
        {
            return ErrorResponse(id, ex.Code ?? -32603, ex.Message);
        }
        catch (Exception ex)
        {
            return ErrorResponse(id, -32603, ex.Message);
        }
    }

    /// <summary>Handles one JSON-RPC request string and returns the response JSON (null for notifications).</summary>
    public ValueTask<string?> HandleJsonAsync(string json, CancellationToken cancellationToken = default) =>
        HandleJsonAsync(json, requestInfo: null, cancellationToken);

    /// <summary>
    /// Handles one JSON-RPC request string with optional MCP transport/session
    /// metadata used by standalone call tracing.
    /// </summary>
    public async ValueTask<string?> HandleJsonAsync(
        string json,
        McpRequestInfo? requestInfo,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return JsonSerializer.Serialize(ErrorResponse(default, -32700, "parse error: " + ex.Message), _json);
        }
        using (document)
        {
            var response = await HandleRequestAsync(document.RootElement, requestInfo, cancellationToken)
                .ConfigureAwait(false);
            return response is null ? null : JsonSerializer.Serialize(response.Value, _json);
        }
    }

    /// <summary>Runs a newline-delimited JSON-RPC loop over text streams (stdio style).</summary>
    public async Task ServeStdioAsync(
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var response = await HandleJsonAsync(
                line,
                new McpRequestInfo { Transport = "stdio" },
                cancellationToken).ConfigureAwait(false);
            if (response is not null)
            {
                await output.WriteLineAsync(response).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private Dictionary<string, object?> Initialize(JsonElement parameters)
    {
        if (parameters.ValueKind == JsonValueKind.Object)
        {
            if (parameters.TryGetProperty("protocolVersion", out var protocolVersion) &&
                protocolVersion.ValueKind == JsonValueKind.String &&
                protocolVersion.GetString() is { Length: > 0 } version)
            {
                _protocolVersion = version;
            }
            if (parameters.TryGetProperty("clientInfo", out var clientInfo) &&
                clientInfo.ValueKind == JsonValueKind.Object)
            {
                if (clientInfo.TryGetProperty("name", out var clientName) &&
                    clientName.ValueKind == JsonValueKind.String)
                {
                    _clientName = clientName.GetString() ?? "";
                }
                if (clientInfo.TryGetProperty("version", out var clientVersion) &&
                    clientVersion.ValueKind == JsonValueKind.String)
                {
                    _clientVersion = clientVersion.GetString() ?? "";
                }
            }
        }
        return new Dictionary<string, object?>
        {
            ["protocolVersion"] = _protocolVersion,
            ["capabilities"] = new Dictionary<string, object?>
            {
                ["tools"] = new Dictionary<string, object?> { ["listChanged"] = false },
                ["resources"] = new Dictionary<string, object?>
                {
                    ["subscribe"] = false,
                    ["listChanged"] = false,
                },
                ["prompts"] = new Dictionary<string, object?> { ["listChanged"] = false },
            },
            ["serverInfo"] = new Dictionary<string, object?>
            {
                ["name"] = Name,
                ["version"] = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            },
            ["instructions"] = Instructions,
        };
    }

    private McpRequestInfo EffectiveRequestInfo(McpRequestInfo? provided)
    {
        provided ??= new McpRequestInfo();
        return provided with
        {
            ProtocolVersion = string.IsNullOrEmpty(provided.ProtocolVersion)
                ? _protocolVersion
                : provided.ProtocolVersion,
            ClientName = string.IsNullOrEmpty(provided.ClientName) ? _clientName : provided.ClientName,
            ClientVersion = string.IsNullOrEmpty(provided.ClientVersion)
                ? _clientVersion
                : provided.ClientVersion,
        };
    }

    private Dictionary<string, object?> ListTools()
    {
        var items = _tools.Select(tool =>
        {
            var item = new Dictionary<string, object?>
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = ParseSchema(tool.ParametersSchema),
            };
            if (tool.Destructive)
            {
                item["annotations"] = new Dictionary<string, object?> { ["destructiveHint"] = true };
            }
            return item;
        }).ToArray();
        return new Dictionary<string, object?> { ["tools"] = items };
    }

    private async ValueTask<Dictionary<string, object?>> CallToolAsync(
        JsonElement parameters,
        McpRequestInfo? requestInfo,
        CancellationToken cancellationToken)
    {
        var name = GetString(parameters, "name") ?? "";
        if (name.Length == 0)
        {
            throw new McpException("tool name is required", -32602);
        }
        var tool = _tools.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (tool is null)
        {
            throw new McpException($"unknown tool: '{name}'", -32602);
        }
        var argumentsJson = parameters.ValueKind == JsonValueKind.Object &&
                            parameters.TryGetProperty("arguments", out var arguments)
            ? arguments.GetRawText()
            : "{}";
        var effectiveInfo = EffectiveRequestInfo(requestInfo);
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        object? result = null;
        string? text = null;
        Exception? caught = null;
        var canceled = false;
        try
        {
            using (McpRequestContext.Bind(effectiveInfo))
            {
                result = await tool.Handler(
                    argumentsJson,
                    new ToolInvocationContext(_resources, "mcp-call"),
                    cancellationToken).ConfigureAwait(false);
            }
            text = result switch
            {
                null => "",
                string value => value,
                _ => JsonSerializer.Serialize(result, result.GetType(), _json),
            };
        }
        catch (OperationCanceledException ex)
        {
            caught = ex;
            canceled = true;
        }
        catch (Exception ex)
        {
            caught = ex;
        }
        stopwatch.Stop();
        if (_tracer is not null)
        {
            await _tracer.TraceAsync(
                tool.Name,
                argumentsJson,
                result,
                text,
                caught,
                startedAt,
                stopwatch.Elapsed,
                effectiveInfo).ConfigureAwait(false);
        }
        if (canceled)
        {
            throw caught!;
        }
        if (caught is not null)
        {
            return new Dictionary<string, object?>
            {
                ["content"] = new object[]
                {
                    new Dictionary<string, object?> { ["type"] = "text", ["text"] = caught.Message },
                },
                ["isError"] = true,
            };
        }
        return new Dictionary<string, object?>
        {
            ["content"] = new object[]
            {
                new Dictionary<string, object?> { ["type"] = "text", ["text"] = text ?? "" },
            },
            ["isError"] = false,
        };
    }

    private Dictionary<string, object?> ListResourceTemplates()
    {
        if (Context is null)
        {
            return new Dictionary<string, object?> { ["resourceTemplates"] = Array.Empty<object>() };
        }
        return new Dictionary<string, object?>
        {
            ["resourceTemplates"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["uriTemplate"] = "context://artifacts/{artifact_type}",
                    ["name"] = "Artifacts by type",
                    ["description"] = "List active artifacts of a given type name.",
                    ["mimeType"] = "application/json",
                },
                new Dictionary<string, object?>
                {
                    ["uriTemplate"] = "context://artifact/{artifact_id}",
                    ["name"] = "Artifact by id",
                    ["description"] = "Read one active artifact with its current data and version.",
                    ["mimeType"] = "application/json",
                },
            },
        };
    }

    private Dictionary<string, object?> ReadResource(JsonElement parameters)
    {
        var uri = GetString(parameters, "uri") ?? "";
        if (Context is null || string.IsNullOrWhiteSpace(uri))
        {
            throw new McpException("unknown resource: " + uri, -32602);
        }
        string body;
        if (uri.StartsWith("context://artifacts/", StringComparison.Ordinal))
        {
            var typeName = Uri.UnescapeDataString(uri["context://artifacts/".Length..]);
            var matches = Context.ListAll()
                .Where(artifact => string.Equals(artifact.DataType.Name, typeName, StringComparison.Ordinal) ||
                                   string.Equals(UiShortType(artifact.TypeId), typeName, StringComparison.Ordinal))
                .OrderByDescending(artifact => artifact.CreatedAt)
                .Select(SerializeArtifact)
                .ToArray();
            body = JsonSerializer.Serialize(matches, _json);
        }
        else if (uri.StartsWith("context://artifact/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(uri["context://artifact/".Length..]);
            var artifact = Context.Get(id);
            body = artifact is null
                ? JsonSerializer.Serialize(new Dictionary<string, object?> { ["error"] = $"no artifact with id '{id}'" }, _json)
                : JsonSerializer.Serialize(SerializeArtifact(artifact), _json);
        }
        else
        {
            throw new McpException("unknown resource: " + uri, -32602);
        }
        return new Dictionary<string, object?>
        {
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["uri"] = uri,
                    ["mimeType"] = "application/json",
                    ["text"] = body,
                },
            },
        };
    }

    private Dictionary<string, object?> SerializeArtifact(IArtifact artifact) => new()
    {
        ["id"] = artifact.Id,
        ["type"] = artifact.DataType.Name,
        ["version"] = artifact.Version,
        ["data"] = JsonSerializer.SerializeToElement(artifact.Data, artifact.DataType, _json),
    };

    private object ParseSchema(string schema)
    {
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(schema) ? "{\"type\":\"object\",\"properties\":{}}" : schema);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?> { ["type"] = "object", ["properties"] = new Dictionary<string, object?>() };
        }
    }

    private JsonElement ErrorResponse(JsonElement id, int code, string message) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.ValueKind == JsonValueKind.Undefined ? null : id.Clone(),
            ["error"] = new Dictionary<string, object?>
            {
                ["code"] = code,
                ["message"] = message,
            },
        }, _json);

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string UiShortType(string typeId)
    {
        var dot = typeId.LastIndexOf('.');
        return dot >= 0 ? typeId[(dot + 1)..] : typeId;
    }
}
