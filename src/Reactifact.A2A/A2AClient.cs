using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
namespace Reactifact.A2A;
/// <summary>JSON-RPC A2A 0.3 client for one remote server URL.</summary>
public sealed class A2AClient
{
    /// <summary>Well-known agent card path.</summary>
    public const string AgentCardPath = "/.well-known/agent-card.json";
    /// <summary>Legacy agent card path.</summary>
    public const string LegacyAgentCardPath = "/.well-known/agent.json";
    private readonly HttpClient _http;
    private readonly IReadOnlyDictionary<string, string> _headers;
    /// <summary>Creates a client for the JSON-RPC endpoint <paramref name="url"/>.</summary>
    public A2AClient(string url, string? cardUrl = null, IReadOnlyDictionary<string, string>? headers = null, double timeout = 30.0, HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        Url = url.TrimEnd('/');
        var uri = new Uri(Url);
        CardUrl = cardUrl ?? $"{uri.Scheme}://{uri.Authority}{AgentCardPath}";
        _headers = headers ?? new Dictionary<string, string>();
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(timeout) };
    }
    /// <summary>JSON-RPC endpoint URL.</summary>
    public string Url { get; }
    /// <summary>Agent Card URL.</summary>
    public string CardUrl { get; }
    /// <summary>Fetches the Agent Card.</summary>
    public async Task<AgentCard> FetchAgentCardAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, CardUrl);
        AddHeaders(request);
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return (await JsonSerializer.DeserializeAsync<AgentCard>(stream, JsonDefaults.Options, cancellationToken).ConfigureAwait(false))!;
    }
    /// <summary>Sends a message via <c>message/send</c> and returns a Task or Message.</summary>
    public async Task<object> SendAsync(string message, string? taskId = null, string? contextId = null, bool blocking = true, CancellationToken cancellationToken = default)
    {
        var msg = A2AMessage.User(message, taskId, contextId);
        var parameters = new Dictionary<string, object?>
        {
            ["message"] = msg,
            ["configuration"] = blocking ? null : new Dictionary<string, object?> { ["blocking"] = false },
            ["metadata"] = new Dictionary<string, object?>(),
        };
        var result = await RpcAsync("message/send", parameters, cancellationToken).ConfigureAwait(false);
        var parsed = A2AHelpers.ParseResult(result);
        if (parsed is A2ATask or A2AMessage) return parsed;
        throw new A2AError(A2AErrorCode.InternalError, "unexpected message/send result");
    }
    /// <summary>Gets a task via <c>tasks/get</c>.</summary>
    public async Task<A2ATask> GetTaskAsync(string taskId, int? historyLength = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        var parameters = new Dictionary<string, object?> { ["id"] = taskId };
        if (historyLength is not null) parameters["historyLength"] = historyLength;
        return A2AHelpers.ParseResult(await RpcAsync("tasks/get", parameters, cancellationToken).ConfigureAwait(false)) as A2ATask
               ?? throw new A2AError(A2AErrorCode.InternalError, "unexpected tasks/get result");
    }
    /// <summary>Cancels a task via <c>tasks/cancel</c>.</summary>
    public async Task<A2ATask> CancelTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        return A2AHelpers.ParseResult(await RpcAsync("tasks/cancel", new Dictionary<string, object?> { ["id"] = taskId }, cancellationToken).ConfigureAwait(false)) as A2ATask
               ?? throw new A2AError(A2AErrorCode.InternalError, "unexpected tasks/cancel result");
    }
    /// <summary>Streams <c>message/stream</c> SSE result payloads.</summary>
    public async IAsyncEnumerable<JsonElement> StreamAsync(string message, string? taskId = null, string? contextId = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = new JSONRPCRequest
        {
            Id = Guid.NewGuid().ToString("N"),
            Method = "message/stream",
            Params = JsonSerializer.SerializeToElement(new A2AMessageSendParams { Message = A2AMessage.User(message, taskId, contextId) }, JsonDefaults.Options),
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = new StringContent(JsonSerializer.Serialize(request, JsonDefaults.Options), Encoding.UTF8, "application/json"),
        };
        AddHeaders(httpRequest);
        using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            var data = line[5..].Trim();
            if (data.Length == 0 || data == "[DONE]")
            {
                continue;
            }
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                throw new A2AError(error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString() ?? "");
            }
            if (root.TryGetProperty("result", out var result) && result.ValueKind != JsonValueKind.Null)
            {
                yield return result.Clone();
            }
        }
    }
    private async Task<JsonElement> RpcAsync(string method, object parameters, CancellationToken cancellationToken)
    {
        var request = new JSONRPCRequest
        {
            Id = Guid.NewGuid().ToString("N"),
            Method = method,
            Params = JsonSerializer.SerializeToElement(parameters, JsonDefaults.Options),
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = new StringContent(JsonSerializer.Serialize(request, JsonDefaults.Options), Encoding.UTF8, "application/json"),
        };
        AddHeaders(message);
        using var response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
        {
            var code = error.TryGetProperty("code", out var codeElement) ? codeElement.GetInt32() : A2AErrorCode.InternalError;
            var text = error.TryGetProperty("message", out var messageElement) ? messageElement.GetString() ?? "" : "";
            throw new A2AError(code, text, error.TryGetProperty("data", out var data) ? data.Clone() : null);
        }
        return root.TryGetProperty("result", out var result) ? result.Clone() : default;
    }
    private void AddHeaders(HttpRequestMessage request)
    {
        foreach (var pair in _headers)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
    }
}
