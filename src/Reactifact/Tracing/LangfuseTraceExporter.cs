using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reactifact;

/// <summary>Configuration for <see cref="LangfuseTraceExporter"/>.</summary>
public sealed class LangfuseTraceOptions
{
    /// <summary>Langfuse base URL (default <c>http://localhost:3000</c>).</summary>
    public string Host { get; set; } = "http://localhost:3000";

    /// <summary>Langfuse public key (Basic auth username).</summary>
    public string PublicKey { get; set; } = "";

    /// <summary>Langfuse secret key (Basic auth password).</summary>
    public string SecretKey { get; set; } = "";

    /// <summary>Trace display name (defaults to the flow name).</summary>
    public string TraceName { get; set; } = "";

    /// <summary>Maximum number of spans exported per trace (default 200).</summary>
    public int MaxSpans { get; set; } = 200;

    /// <summary>HTTP timeout (default 10 seconds).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Optional injected HTTP client (not disposed by the exporter).</summary>
    public HttpClient? HttpClient { get; set; }

    /// <summary>Validates the options.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Langfuse host is required", nameof(Host));
        }
        if (string.IsNullOrWhiteSpace(PublicKey) || string.IsNullOrWhiteSpace(SecretKey))
        {
            throw new ArgumentException("Langfuse public and secret keys are required", nameof(PublicKey));
        }
        if (MaxSpans < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSpans), "MaxSpans must be >= 1");
        }
        if (Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Timeout), "Timeout must be positive");
        }
    }
}

/// <summary>
/// Exports Reactifact <see cref="RunTrace"/> records to Langfuse over its OTLP
/// JSON/HTTP ingestion endpoint (<c>/api/public/otel/v1/traces</c>). Best-effort:
/// callers isolate transport errors so tracing never breaks a turn.
/// </summary>
public sealed class LangfuseTraceExporter : ITraceExporter, IDisposable
{
    private readonly LangfuseTraceOptions _options;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly Uri _endpoint;

    /// <summary>Creates an exporter from options.</summary>
    public LangfuseTraceExporter(LangfuseTraceOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _client = options.HttpClient ?? new HttpClient
        {
            Timeout = options.Timeout,
        };
        _ownsClient = options.HttpClient is null;
        _endpoint = new Uri(options.Host.TrimEnd('/') + "/api/public/otel/v1/traces");
    }

    /// <inheritdoc />
    public async ValueTask ExportAsync(RunTrace trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var payload = BuildPayload(trace);
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        var credentials = Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{_options.PublicKey}:{_options.SecretKey}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException(
                $"Langfuse OTLP export returned HTTP {(int)response.StatusCode}: {body}");
        }
    }

    /// <summary>Builds the OTLP JSON payload for a trace (public for tests/diagnostics).</summary>
    public Dictionary<string, object?> BuildPayload(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var traceId = HexHash(trace.Id, 32);
        var rootSpanId = HexHash("root:" + trace.Id, 16);
        var spans = new List<Dictionary<string, object?>>();
        var rootStart = trace.StartedAt;
        var nodeSpanIds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var nodeStarts = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var maxSpans = Math.Max(1, _options.MaxSpans);
        spans.Add(BuildSpan(
            traceId,
            rootSpanId,
            "",
            string.IsNullOrWhiteSpace(_options.TraceName) ? trace.Flow : _options.TraceName,
            rootStart,
            Math.Max(0, trace.DurationMs),
            trace.Outcome == RunOutcome.Completed ? null : trace.Outcome.ToString(),
            RootAttributes(trace)));
        foreach (var node in trace.Spans)
        {
            if (spans.Count >= maxSpans)
            {
                break;
            }
            var spanId = HexHash($"node:{trace.Id}:{node.Generation}:{node.Index}:{node.Node}", 16);
            var key = NodeKey(node.Node, node.Generation);
            nodeSpanIds.TryAdd(key, []);
            nodeSpanIds[key].Add(spanId);
            nodeStarts[key] = node.StartedAt;
            spans.Add(BuildSpan(
                traceId,
                spanId,
                rootSpanId,
                node.Node,
                node.StartedAt,
                Math.Max(0, node.DurationMs),
                node.Succeeded ? null : node.Error ?? "node failed",
                NodeAttributes(trace, node)));
            foreach (var operation in node.Operations)
            {
                if (spans.Count >= maxSpans)
                {
                    break;
                }
                var opStart = operation.StartedAt ?? node.StartedAt;
                var opSpanId = HexHash(
                    $"op:{trace.Id}:{node.Generation}:{node.Index}:{operation.Sequence}:{operation.Id}", 16);
                var parent = string.IsNullOrEmpty(operation.ParentId)
                    ? spanId
                    : HexHash(
                        $"op:{trace.Id}:{node.Generation}:{node.Index}:0:{operation.ParentId}", 16);
                var attrs = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["langfuse.observation.type"] = "span",
                    ["reactifact.operation.kind"] = operation.Kind,
                    ["reactifact.operation.id"] = operation.Id,
                    ["reactifact.operation.depth"] = operation.Depth,
                    ["reactifact.operation.ok"] = operation.Ok,
                };
                foreach (var pair in operation.Attributes)
                {
                    attrs[$"reactifact.operation.{pair.Key}"] = pair.Value;
                }
                spans.Add(BuildSpan(
                    traceId,
                    opSpanId,
                    parent,
                    string.IsNullOrWhiteSpace(operation.Name) ? operation.Kind : operation.Name,
                    opStart,
                    Math.Max(0, operation.LatencyMs),
                    operation.Ok ? null : operation.Error ?? "operation failed",
                    attrs));
            }
        }
        foreach (var tool in trace.ToolCalls)
        {
            if (spans.Count >= maxSpans)
            {
                break;
            }
            var parent = FindParent(nodeSpanIds, tool.Node, tool.Generation, rootSpanId);
            var start = tool.StartedAt ?? (tool.Node is not null && tool.Generation is { } generation &&
                                           nodeStarts.TryGetValue(NodeKey(tool.Node, generation), out var nodeStart)
                ? nodeStart
                : rootStart);
            var attrs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["langfuse.observation.type"] = "tool",
                ["reactifact.tool.name"] = tool.Name,
                ["reactifact.tool.group"] = tool.Group ?? "",
                ["reactifact.tool.sequence"] = tool.Sequence,
                ["reactifact.tool.succeeded"] = tool.Succeeded,
            };
            if (!string.IsNullOrEmpty(tool.Arguments))
            {
                attrs["langfuse.observation.input"] = Clip(tool.Arguments, 2000);
            }
            if (!string.IsNullOrEmpty(tool.Output))
            {
                attrs["langfuse.observation.output"] = Clip(tool.Output, 4000);
            }
            spans.Add(BuildSpan(
                traceId,
                HexHash($"tool:{trace.Id}:{tool.Sequence}:{tool.Name}", 16),
                parent,
                tool.Name,
                start,
                Math.Max(0, tool.DurationMs),
                tool.Succeeded ? null : tool.Error ?? "tool failed",
                attrs));
        }
        foreach (var call in trace.LlmCalls)
        {
            if (spans.Count >= maxSpans)
            {
                break;
            }
            var parent = FindParent(nodeSpanIds, call.Node, call.Generation, rootSpanId);
            var start = call.StartedAt ?? (call.Node is not null && call.Generation is { } generation &&
                                           nodeStarts.TryGetValue(NodeKey(call.Node, generation), out var nodeStart)
                ? nodeStart
                : rootStart);
            var model = call.Model ?? "";
            var attrs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["langfuse.observation.type"] = "generation",
                ["langfuse.observation.model.name"] = model,
                ["gen_ai.request.model"] = model,
                ["reactifact.llm.provider"] = call.Provider ?? "",
                ["reactifact.llm.sequence"] = call.Sequence,
                ["reactifact.llm.succeeded"] = call.Succeeded,
            };
            if (call.PromptTokens is { } promptTokens)
            {
                attrs["langfuse.observation.usage_details.input"] = promptTokens;
            }
            if (call.CompletionTokens is { } completionTokens)
            {
                attrs["langfuse.observation.usage_details.output"] = completionTokens;
            }
            if (call.Messages.Count > 0)
            {
                var input = JsonSerializer.Serialize(
                    call.Messages.Select(message => new Dictionary<string, object?>
                    {
                        ["role"] = message.Role,
                        ["content"] = message.Content,
                    }).ToArray(),
                    JsonDefaults.Options);
                attrs["langfuse.observation.input"] = Clip(input, 4000);
            }
            if (!string.IsNullOrEmpty(call.Response))
            {
                attrs["langfuse.observation.output"] = Clip(call.Response, 4000);
            }
            spans.Add(BuildSpan(
                traceId,
                HexHash($"llm:{trace.Id}:{call.Sequence}:{call.Node}:{call.Generation}", 16),
                parent,
                string.IsNullOrEmpty(model) ? "llm" : model,
                start,
                Math.Max(0, call.DurationMs),
                call.Succeeded ? null : call.Error ?? "llm call failed",
                attrs));
        }
        var resourceAttributes = new List<Dictionary<string, object?>>
        {
            Attribute("service.name", "reactifact"),
            Attribute("service.version", typeof(LangfuseTraceExporter).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"),
        };
        foreach (var pair in trace.Metadata)
        {
            resourceAttributes.Add(Attribute($"reactifact.metadata.{pair.Key}", pair.Value));
        }
        return new Dictionary<string, object?>
        {
            ["resourceSpans"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["resource"] = new Dictionary<string, object?>
                    {
                        ["attributes"] = resourceAttributes,
                    },
                    ["scopeSpans"] = new object[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["scope"] = new Dictionary<string, object?>
                            {
                                ["name"] = "reactifact",
                                ["version"] = typeof(LangfuseTraceExporter).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                            },
                            ["spans"] = spans,
                        },
                    },
                },
            },
        };
    }

    private static Dictionary<string, object?> RootAttributes(RunTrace trace)
    {
        var name = trace.Flow;
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["langfuse.trace.name"] = name,
            ["reactifact.flow"] = trace.Flow,
            ["reactifact.outcome"] = trace.Outcome.ToString(),
            ["reactifact.trace_id"] = trace.Id,
            ["reactifact.hash"] = trace.Hash,
            ["reactifact.runs"] = trace.Runs,
            ["reactifact.iterations"] = trace.Iterations,
            ["reactifact.errors"] = trace.Errors,
            ["reactifact.scope"] = trace.Scope,
        };
        if (!string.IsNullOrEmpty(trace.SessionId))
        {
            attributes["langfuse.session.id"] = trace.SessionId;
        }
        if (!string.IsNullOrEmpty(trace.OwnerId))
        {
            attributes["langfuse.user.id"] = trace.OwnerId;
        }
        foreach (var pair in trace.Metadata)
        {
            attributes[$"langfuse.trace.metadata.{pair.Key}"] = pair.Value;
        }
        return attributes;
    }

    private static Dictionary<string, object?> NodeAttributes(RunTrace trace, NodeSpan node)
    {
        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["langfuse.observation.type"] = "span",
            ["reactifact.node"] = node.Node,
            ["reactifact.stage"] = node.Stage ?? "",
            ["reactifact.generation"] = node.Generation,
            ["reactifact.index"] = node.Index,
            ["reactifact.priority"] = node.Priority,
            ["reactifact.committed"] = node.Committed,
            ["reactifact.succeeded"] = node.Succeeded,
            ["reactifact.reads"] = node.Reads.Count,
            ["reactifact.writes"] = node.Writes.Count,
        };
        if (!string.IsNullOrEmpty(node.EventArtifactType))
        {
            attributes["reactifact.trigger_type"] = node.EventArtifactType;
        }
        foreach (var pair in trace.Metadata)
        {
            attributes[$"langfuse.trace.metadata.{pair.Key}"] = pair.Value;
        }
        return attributes;
    }

    private static string FindParent(
        Dictionary<string, List<string>> nodeSpanIds,
        string? node,
        int? generation,
        string fallback)
    {
        if (string.IsNullOrEmpty(node) || generation is null)
        {
            return fallback;
        }
        return nodeSpanIds.TryGetValue(NodeKey(node, generation.Value), out var ids) && ids.Count > 0
            ? ids[0]
            : fallback;
    }

    private static string NodeKey(string? node, int generation) => $"{node ?? ""}:{generation}";

    private static Dictionary<string, object?> BuildSpan(
        string traceId,
        string spanId,
        string parentSpanId,
        string name,
        DateTimeOffset startedAt,
        double durationMs,
        string? error,
        Dictionary<string, object?> attributes)
    {
        var startNanos = startedAt.ToUnixTimeMilliseconds() * 1_000_000L;
        var endNanos = startNanos + (long)Math.Max(0, durationMs * 1_000_000);
        var span = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["traceId"] = traceId,
            ["spanId"] = spanId,
            ["parentSpanId"] = parentSpanId,
            ["name"] = name,
            ["kind"] = 1,
            ["startTimeUnixNano"] = startNanos.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["endTimeUnixNano"] = endNanos.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["attributes"] = attributes.Select(pair => Attribute(pair.Key, pair.Value)).ToList(),
            ["status"] = error is null
                ? new Dictionary<string, object?> { ["code"] = 1 }
                : new Dictionary<string, object?>
                {
                    ["code"] = 2,
                    ["message"] = Clip(error, 500),
                },
        };
        if (!string.IsNullOrEmpty(parentSpanId))
        {
            span["parentSpanId"] = parentSpanId;
        }
        return span;
    }

    private static Dictionary<string, object?> Attribute(string key, object? value)
    {
        var any = new Dictionary<string, object?>();
        switch (value)
        {
            case null:
                any["stringValue"] = "";
                break;
            case bool flag:
                any["boolValue"] = flag;
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                any["intValue"] = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                break;
            case float or double or decimal:
                any["doubleValue"] = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
                break;
            case System.Collections.IEnumerable list and not string:
                any["arrayValue"] = new Dictionary<string, object?>
                {
                    ["values"] = list.Cast<object?>()
                        .Select(item => Attribute("item", item)["value"])
                        .ToList(),
                };
                break;
            default:
                any["stringValue"] = Clip(value.ToString() ?? "", 4000);
                break;
        }
        return new Dictionary<string, object?>
        {
            ["key"] = key,
            ["value"] = any,
        };
    }

    private static string Clip(string value, int maxChars) =>
        value.Length <= maxChars ? value : value[..maxChars];

    private static string HexHash(string value, int length) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..length];

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
