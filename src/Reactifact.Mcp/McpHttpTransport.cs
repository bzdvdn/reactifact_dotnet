using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Reactifact.Mcp;

internal sealed class McpHttpTransport : IMcpTransport
{
    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly bool _ownsHttp;
    private readonly object _gate = new();
    private long _nextId;
    private string? _sessionId;
    private string? _protocolVersion;

    public McpHttpTransport(
        Uri url,
        HttpClient? http = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        _url = url ?? throw new ArgumentNullException(nameof(url));
        _http = http ?? new HttpClient();
        _ownsHttp = http is null;
        _headers = headers ?? new Dictionary<string, string>();
    }

    public async ValueTask<JsonElement> SendRequestAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };
        using var request = BuildRequest(payload);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        CaptureSession(response);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new McpException($"MCP HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
        }
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new McpException($"MCP response for '{method}' was empty");
        }
        JsonDocument document;
        if (response.Content.Headers.ContentType?.MediaType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true)
        {
            document = ParseSseResponse(method, body, id);
        }
        else
        {
            document = ParseJsonResponse(method, body);
        }
        using (document)
        {
            return ExtractResult(method, document.RootElement);
        }
    }

    public async ValueTask SendNotificationAsync(
        string method,
        JsonElement? parameters,
        CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        };
        using var request = BuildRequest(payload);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        CaptureSession(response);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new McpException($"MCP HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {body}");
        }
    }

    private HttpRequestMessage BuildRequest(object payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload, Reactifact.JsonDefaults.Options),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        foreach (var pair in _headers)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(_sessionId))
            {
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
            }
            if (!string.IsNullOrEmpty(_protocolVersion))
            {
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
            }
        }
        return request;
    }

    private void CaptureSession(HttpResponseMessage response)
    {
        lock (_gate)
        {
            if (response.Headers.TryGetValues("Mcp-Session-Id", out var values))
            {
                _sessionId = values.FirstOrDefault() ?? _sessionId;
            }
        }
    }

    private static JsonDocument ParseJsonResponse(string method, string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new McpException($"MCP response for '{method}' is invalid JSON: {ex.Message}");
        }
    }

    private static JsonDocument ParseSseResponse(string method, string body, long id)
    {
        JsonDocument? fallback = null;
        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]")
            {
                continue;
            }
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(data);
            }
            catch (JsonException)
            {
                continue;
            }
            if (document.RootElement.TryGetProperty("id", out var responseId) &&
                responseId.ValueKind == JsonValueKind.Number &&
                responseId.TryGetInt64(out var parsedId) &&
                parsedId == id)
            {
                fallback?.Dispose();
                return document;
            }
            fallback ??= document;
        }
        fallback?.Dispose();
        throw new McpException($"MCP SSE response for '{method}' did not contain response id {id}");
    }

    private JsonElement ExtractResult(string method, JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() ?? "MCP error"
                : "MCP error";
            int? code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number &&
                        c.TryGetInt32(out var parsed) ? parsed : null;
            var data = error.TryGetProperty("data", out var d) ? d.GetRawText() : null;
            throw new McpException($"MCP '{method}': {message}", code, data);
        }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result))
        {
            if (method == "initialize" &&
                result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("protocolVersion", out var version) &&
                version.ValueKind == JsonValueKind.String)
            {
                lock (_gate)
                {
                    _protocolVersion = version.GetString();
                }
            }
            return result.Clone();
        }
        return root.Clone();
    }

    public ValueTask DisposeAsync()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
