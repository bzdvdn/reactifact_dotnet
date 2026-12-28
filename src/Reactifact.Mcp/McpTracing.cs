using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Reactifact.Mcp;

/// <summary>Typed trace artifact for one MCP <c>tools/call</c> invocation.</summary>
public sealed record McpToolCall
{
    /// <summary>Called tool name.</summary>
    public string Tool { get; init; } = "";

    /// <summary>Recorded arguments; empty when argument recording is disabled.</summary>
    public IReadOnlyDictionary<string, object?> Arguments { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Recorded, redacted and bounded output preview.</summary>
    public string ResultPreview { get; init; } = "";

    /// <summary>True when the call failed or the optional error classifier flagged it.</summary>
    public bool IsError { get; init; }

    /// <summary>Error or classification message, when any.</summary>
    public string? Error { get; init; }

    /// <summary>Call duration in milliseconds.</summary>
    public double DurationMs { get; init; }
}

/// <summary>Best-effort MCP protocol metadata for one <c>tools/call</c>.</summary>
public sealed record McpRequestInfo
{
    /// <summary>Called tool name.</summary>
    public string Tool { get; init; } = "";

    /// <summary>JSON-RPC request id, when known.</summary>
    public string RequestId { get; init; } = "";

    /// <summary>Transport kind, for example <c>stdio</c> or <c>http</c>.</summary>
    public string Transport { get; init; } = "";

    /// <summary>Negotiated MCP protocol version.</summary>
    public string ProtocolVersion { get; init; } = "";

    /// <summary>MCP client name from <c>initialize.clientInfo.name</c>.</summary>
    public string ClientName { get; init; } = "";

    /// <summary>MCP client version from <c>initialize.clientInfo.version</c>.</summary>
    public string ClientVersion { get; init; } = "";

    /// <summary>Transport session id, when available.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Authenticated caller user id, when known (never copied to trace metadata as a secret).</summary>
    public string UserId { get; init; } = "";

    /// <summary>
    /// Raw caller bearer token for per-user lookups inside tools. Never
    /// recorded in trace metadata or arguments.
    /// </summary>
    public string Token { get; init; } = "";

    /// <summary>Verified caller claims (for example JWT payload), when available.</summary>
    public IReadOnlyDictionary<string, object?> Claims { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Transport headers, when captured by the host.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Non-empty request metadata fields keyed with the <c>mcp_</c> prefix.</summary>
    public IReadOnlyDictionary<string, string> ToMetadata()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("mcp_tool", Tool);
        Add("mcp_request_id", RequestId);
        Add("mcp_transport", Transport);
        Add("mcp_protocol_version", ProtocolVersion);
        Add("mcp_client_name", ClientName);
        Add("mcp_client_version", ClientVersion);
        Add("mcp_session_id", SessionId);
        Add("mcp_user_id", UserId);
        return values;

        void Add(string key, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                values[key] = value;
            }
        }
    }
}

/// <summary>Per-call trace identity for an MCP server invocation.</summary>
public sealed record McpTraceContext
{
    /// <summary>Workspace/tenant scope stored on the trace.</summary>
    public string Scope { get; init; } = "";

    /// <summary>Session id stored on the trace.</summary>
    public string SessionId { get; init; } = "";

    /// <summary>Additional metadata stored as strings on the trace.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>
/// Policy for tracing MCP server tool calls as standalone <see cref="RunTrace"/>
/// records. Tracing is observational: a store or callback failure is logged and
/// never changes the tool response.
/// </summary>
public sealed class McpTraceConfig
{
    /// <summary>Default argument names whose values are masked (case-insensitive substring match).</summary>
    public static IReadOnlyList<string> DefaultSensitiveKeys { get; } =
    [
        "token",
        "secret",
        "password",
        "authorization",
        "cookie",
        "api_key",
        "apikey",
    ];

    /// <summary>Trace store written for each call, or null to disable persistence.</summary>
    public ITraceStore? TraceStore { get; init; }

    /// <summary>Optional per-call trace store provider (resolved for each call).</summary>
    public Func<ITraceStore?>? TraceStoreProvider { get; init; }

    /// <summary>Static per-call trace identity.</summary>
    public McpTraceContext? Context { get; init; }

    /// <summary>Optional per-call context factory; receives resolved request metadata.</summary>
    public Func<McpRequestInfo, McpTraceContext>? ContextFactory { get; init; }

    /// <summary>Record tool arguments (default false).</summary>
    public bool RecordArguments { get; init; }

    /// <summary>Record a bounded, redacted output preview (default true).</summary>
    public bool RecordOutput { get; init; } = true;

    /// <summary>Optional redactor applied to recorded arguments, output and errors.</summary>
    public IRedactor? Redactor { get; init; }

    /// <summary>Argument names to mask; empty disables key masking.</summary>
    public IReadOnlyList<string> SensitiveKeys { get; init; } = DefaultSensitiveKeys;

    /// <summary>Optional maximum serialized size of recorded call data and texts.</summary>
    public int? MaxDataChars { get; init; }

    /// <summary>Optional classifier marking application-level error payloads in the trace only.</summary>
    public Func<object?, string?>? ClassifyError { get; init; }

    /// <summary>Trace flow name (default <c>mcp</c>).</summary>
    public string FlowName { get; init; } = "mcp";

    /// <summary>Optional best-effort trace exporters invoked after a call trace is built.</summary>
    public IReadOnlyList<ITraceExporter> Exporters { get; init; } = [];
}

/// <summary>Default trace-table columns for server-side MCP calls.</summary>
public static class McpTraceColumns
{
    /// <summary>Returns a column extracting the typed <see cref="McpToolCall"/> tool name.</summary>
    public static IReadOnlyList<TraceColumn> Default() =>
    [
        new TraceColumn
        {
            Label = "MCP tool",
            Field = "tool",
            Agent = "mcp",
            Type = nameof(McpToolCall),
            Direction = TraceColumnDirection.Write,
            Scope = TraceColumnScope.Run,
        },
    ];
}

internal sealed class McpTracer(McpTraceConfig config, ILogger? logger)
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Options;

    public async ValueTask TraceAsync(
        string toolName,
        string argumentsJson,
        object? result,
        string? outputText,
        Exception? error,
        DateTimeOffset startedAt,
        TimeSpan duration,
        McpRequestInfo? requestInfo)
    {
        try
        {
            var info = (requestInfo ?? new McpRequestInfo()) with { Tool = toolName };
            var trace = BuildTrace(toolName, argumentsJson, result, outputText, error, startedAt,
                duration.TotalMilliseconds, info);
            var store = ResolveStore();
            if (store is null)
            {
                return;
            }
            if (store is IAsyncTraceStore asyncStore)
            {
                await asyncStore.SaveAsync(trace, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await Task.Run(() => store.Save(trace)).ConfigureAwait(false);
            }
            foreach (var exporter in config.Exporters)
            {
                try
                {
                    await exporter.ExportAsync(trace, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "MCP trace export failed for tool {Tool}", toolName);
                }
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "MCP trace recording failed for tool {Tool}", toolName);
        }
    }

    private ITraceStore? ResolveStore()
    {
        try
        {
            return config.TraceStoreProvider is not null
                ? config.TraceStoreProvider()
                : config.TraceStore;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "MCP trace store lookup failed");
            return null;
        }
    }

    private RunTrace BuildTrace(
        string toolName,
        string argumentsJson,
        object? result,
        string? outputText,
        Exception? error,
        DateTimeOffset startedAt,
        double durationMs,
        McpRequestInfo info)
    {
        var maxChars = config.MaxDataChars is { } configured ? Math.Max(1, configured) : (int?)null;
        var arguments = config.RecordArguments
            ? SanitizeArguments(argumentsJson, maxChars)
            : new Dictionary<string, object?>(StringComparer.Ordinal);
        var errorRaw = error is not null
            ? $"{error.GetType().Name}: {error.Message}"
            : result is null ? null : ClassifyError(result);
        var errorText = errorRaw is null ? null : Clip(Redact(errorRaw), 500);
        var isError = errorText is not null;
        var outputRedacted = Redact(outputText ?? "");
        var preview = "";
        if (config.RecordOutput)
        {
            int? previewLimit = null;
            if (maxChars is { } limit)
            {
                var argsSize = JsonSerializer.Serialize(arguments, Json).Length;
                previewLimit = Math.Max(64, limit - argsSize - 256);
            }
            preview = Clip(outputRedacted, previewLimit);
        }
        var artifact = new McpToolCall
        {
            Tool = toolName,
            Arguments = arguments,
            ResultPreview = preview,
            IsError = isError,
            Error = errorText,
            DurationMs = Math.Round(durationMs, 3),
        };
        artifact = FitArtifact(artifact, maxChars);
        var artifactJson = JsonSerializer.Serialize(artifact, Json);
        var artifactId = "mcp-tool:" + Guid.NewGuid().ToString("N");
        var typeId = ArtifactTypes.IdOf(typeof(McpToolCall));
        var context = ResolveContext(info);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["channel"] = "mcp" };
        foreach (var pair in context.Metadata)
        {
            metadata[pair.Key] = pair.Value;
        }
        foreach (var pair in info.ToMetadata())
        {
            metadata[pair.Key] = pair.Value;
        }
        metadata["mcp_tool"] = toolName;
        var roundedMs = Math.Round(durationMs, 3);
        var span = new NodeSpan
        {
            Generation = 1,
            Index = 0,
            Node = "mcp",
            Stage = "mcp",
            Priority = 0,
            Trigger = new TraceEvent(EventType.ArtifactCreated, typeId, artifactId),
            EventArtifactType = typeId,
            EventArtifactId = artifactId,
            Writes = [artifactId],
            WriteRefs =
            [
                new ArtifactRef(artifactId, typeId)
                {
                    Version = 1,
                    OpType = "create",
                    Data = artifactJson,
                },
            ],
            Committed = true,
            Succeeded = !isError,
            Isolated = false,
            Error = errorText,
            OutputKind = "create",
            StartedAt = startedAt,
            DurationMs = roundedMs,
        };
        return new RunTrace
        {
            Id = "run:" + Guid.NewGuid().ToString("N")[..16],
            Flow = config.FlowName,
            Outcome = isError ? RunOutcome.Error : RunOutcome.Completed,
            StartedAt = startedAt,
            DurationMs = roundedMs,
            Runs = 1,
            Iterations = 1,
            Errors = isError ? 1 : 0,
            Hash = "",
            Spans = [span],
            ToolCalls =
            [
                new ToolCallSpan
                {
                    Sequence = 1,
                    Name = toolName,
                    Succeeded = !isError,
                    Error = errorText,
                    DurationMs = roundedMs,
                    Node = "mcp",
                    Generation = 1,
                    StartedAt = startedAt,
                    Arguments = config.RecordArguments ? JsonSerializer.Serialize(arguments, Json) : null,
                    Output = config.RecordOutput ? artifact.ResultPreview : null,
                },
            ],
            SessionId = context.SessionId,
            Scope = context.Scope,
            Metadata = metadata,
        };
    }

    private McpTraceContext ResolveContext(McpRequestInfo info)
    {
        try
        {
            return config.ContextFactory?.Invoke(info) ?? config.Context ?? new McpTraceContext();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "MCP trace context lookup failed");
            return new McpTraceContext();
        }
    }

    private Dictionary<string, object?> SanitizeArguments(string argumentsJson, int? maxChars)
    {
        var maxString = maxChars is { } limit ? Math.Clamp(limit / 2, 64, 1000) : 1000;
        object? sanitized;
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            sanitized = SanitizeElement(document.RootElement, maxString);
        }
        catch (JsonException)
        {
            sanitized = new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        var safe = sanitized as Dictionary<string, object?>
                   ?? new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = sanitized };
        if (maxChars is { } cap)
        {
            var encoded = JsonSerializer.Serialize(safe, Json);
            if (encoded.Length > cap)
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["_truncated"] = Clip(encoded, Math.Max(0, cap / 2)),
                };
            }
        }
        return safe;
    }

    private object? SanitizeElement(JsonElement element, int maxString) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(
            property => property.Name,
            property => IsSensitiveKey(property.Name)
                ? "[redacted]"
                : SanitizeElement(property.Value, maxString),
            StringComparer.Ordinal),
        JsonValueKind.Array => element.EnumerateArray()
            .Select(item => SanitizeElement(item, maxString))
            .ToList(),
        JsonValueKind.String => Clip(Redact(element.GetString() ?? ""), maxString),
        JsonValueKind.Number => element.TryGetInt64(out var integer)
            ? integer
            : element.TryGetDecimal(out var exact) ? exact : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private bool IsSensitiveKey(string key) =>
        config.SensitiveKeys.Any(part =>
            !string.IsNullOrEmpty(part) && key.Contains(part, StringComparison.OrdinalIgnoreCase));

    private string Redact(string text)
    {
        if (config.Redactor is null)
        {
            return text;
        }
        try
        {
            return config.Redactor.Redact(text);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "MCP trace redactor failed");
            return "[redacted]";
        }
    }

    private string? ClassifyError(object result)
    {
        if (config.ClassifyError is null)
        {
            return null;
        }
        try
        {
            return config.ClassifyError(result);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "MCP trace error classifier failed");
            return null;
        }
    }

    private static string Clip(string value, int? limit)
    {
        if (limit is null || value.Length <= limit.Value)
        {
            return value;
        }
        if (limit.Value <= 0)
        {
            return "";
        }
        return value[..Math.Max(0, limit.Value - 1)].TrimEnd() + "…";
    }

    private static McpToolCall FitArtifact(McpToolCall artifact, int? maxChars)
    {
        if (maxChars is null)
        {
            return artifact;
        }
        var cap = maxChars.Value;
        string Encoded() => JsonSerializer.Serialize(artifact, Json);
        var encoded = Encoded();
        while (encoded.Length > cap && artifact.ResultPreview.Length > 0)
        {
            var excess = encoded.Length - cap;
            var newLength = Math.Max(0, artifact.ResultPreview.Length - Math.Max(1, excess) - 8);
            if (newLength >= artifact.ResultPreview.Length)
            {
                newLength = artifact.ResultPreview.Length - 1;
            }
            artifact = artifact with { ResultPreview = artifact.ResultPreview[..newLength] };
            encoded = Encoded();
        }
        if (encoded.Length > cap && artifact.Arguments.Count > 0)
        {
            artifact = artifact with { Arguments = new Dictionary<string, object?>(StringComparer.Ordinal) };
            encoded = Encoded();
        }
        while (encoded.Length > cap && !string.IsNullOrEmpty(artifact.Error))
        {
            var excess = encoded.Length - cap;
            var newLength = Math.Max(0, artifact.Error.Length - Math.Max(1, excess) - 8);
            if (newLength >= artifact.Error.Length)
            {
                newLength = artifact.Error.Length - 1;
            }
            var shortened = artifact.Error[..newLength];
            artifact = artifact with { Error = shortened.Length == 0 ? null : shortened };
            encoded = Encoded();
        }
        return artifact;
    }
}
