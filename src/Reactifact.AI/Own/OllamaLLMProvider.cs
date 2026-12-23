using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned provider for Ollama's <c>/api/chat</c> API: text, tool
/// calls, NDJSON streaming, usage counters and structured errors.
/// </summary>
public sealed class OllamaLLMProvider : ILLMProvider
{
    private const string ProviderName = "Ollama provider";
    private readonly HttpClient _http;
    private readonly LLMHttpOptions? _options;

    /// <summary>Creates a provider over an injected <see cref="HttpClient"/>.</summary>
    /// <param name="http">HTTP client used for requests; owned by the caller.</param>
    /// <param name="model">Default model id when <see cref="LLMRequest.Model"/> is null.</param>
    /// <param name="baseUrl">Ollama base URL (default <c>http://localhost:11434</c>).</param>
    /// <param name="apiKey">Optional bearer token for reverse proxies requiring auth.</param>
    /// <param name="options">Optional HTTP/auth/body options.</param>
    public OllamaLLMProvider(
        HttpClient http,
        string model,
        string baseUrl = "http://localhost:11434",
        string? apiKey = null,
        LLMHttpOptions? options = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options;
        Model = !string.IsNullOrWhiteSpace(model)
            ? model
            : throw new ArgumentException("model must be non-empty", nameof(model));
        BaseUrl = !string.IsNullOrWhiteSpace(baseUrl)
            ? baseUrl.TrimEnd('/')
            : throw new ArgumentException("baseUrl must be non-empty", nameof(baseUrl));
        ApiKey = options?.ApiKey ?? apiKey;
    }

    /// <summary>Default model id used when a request does not set one.</summary>
    public string Model { get; }

    /// <summary>Ollama base URL.</summary>
    public string BaseUrl { get; }

    /// <summary>Optional bearer token for authenticated proxies.</summary>
    public string? ApiKey { get; }

    /// <inheritdoc />
    public async ValueTask<LLMResponse> CompleteAsync(
        LLMRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var httpRequest = BuildRequest(request, stream: false);
        using var response = await _http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw ProviderSupport.StatusError(ProviderName, response, body);
        }
        using var document = ProviderSupport.ParseJson(ProviderName, body, (int)response.StatusCode);
        var root = document.RootElement;
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            throw new LLMProviderException(ProviderName + " response has no message: " + body, responseBody: body);
        }
        var callIndex = 0;
        var calls = ReadToolCalls(message, ref callIndex);
        return new LLMResponse
        {
            Message = LLMMessage.Assistant(ProviderSupport.GetString(message, "content"), calls),
            Model = ProviderSupport.GetString(root, "model") ?? request.Model ?? Model,
            Usage = ReadUsage(root),
            FinishReason = ProviderSupport.GetString(root, "done_reason") ?? (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True ? "stop" : null),
            Reasoning = ProviderSupport.GetString(message, "thinking"),
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LLMStreamEvent> StreamAsync(
        LLMRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var httpRequest = BuildRequest(request, stream: true);
        using var response = await _http
            .SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw ProviderSupport.StatusError(ProviderName, response, errorBody);
        }
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        LLMUsage? usage = null;
        var callIndex = 0;
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var parsed = ParseStreamLine(line, ref callIndex);
            usage = parsed.Usage ?? usage;
            foreach (var streamEvent in parsed.Events)
            {
                yield return streamEvent;
            }
            if (parsed.Done)
            {
                break;
            }
        }
        yield return new LLMStreamEvent(Usage: usage, Completed: true);
    }

    private HttpRequestMessage BuildRequest(LLMRequest request, bool stream)
    {
        var messages = new List<Dictionary<string, object?>>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new Dictionary<string, object?>
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt,
            });
        }
        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LLMRole.System:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "system",
                        ["content"] = message.Content ?? "",
                    });
                    break;
                case LLMRole.User:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["content"] = message.Content ?? "",
                    });
                    break;
                case LLMRole.Assistant:
                    {
                        var entry = new Dictionary<string, object?>
                        {
                            ["role"] = "assistant",
                            ["content"] = message.Content ?? "",
                        };
                        if (message.ToolCalls is { Count: > 0 })
                        {
                            entry["tool_calls"] = message.ToolCalls.Select(call => new Dictionary<string, object?>
                            {
                                ["function"] = new Dictionary<string, object?>
                                {
                                    ["name"] = call.Name,
                                    ["arguments"] = ProviderSupport.ArgumentsElement(call.ArgumentsJson),
                                },
                            }).ToArray();
                        }
                        messages.Add(entry);
                        break;
                    }
                case LLMRole.Tool:
                    {
                        var entry = new Dictionary<string, object?>
                        {
                            ["role"] = "tool",
                            ["content"] = message.Content ?? "",
                        };
                        if (!string.IsNullOrWhiteSpace(message.Name))
                        {
                            entry["tool_name"] = message.Name;
                        }
                        messages.Add(entry);
                        break;
                    }
            }
        }
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model ?? Model,
            ["messages"] = messages,
            ["stream"] = stream,
        };
        if (request.Tools.Count > 0)
        {
            payload["tools"] = request.Tools.Select(tool => new Dictionary<string, object?>
            {
                ["type"] = "function",
                ["function"] = new Dictionary<string, object?>
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = ProviderSupport.SchemaElement(ProviderName, tool.ParametersSchema, tool.Name),
                },
            }).ToArray();
        }
        var options = new Dictionary<string, object?>();
        if (request.Temperature is { } temperature)
        {
            options["temperature"] = temperature;
        }
        if (request.MaxOutputTokens is { } maxTokens)
        {
            options["num_predict"] = maxTokens;
        }
        if (options.Count > 0)
        {
            payload["options"] = options;
        }
        ProviderSupport.ApplyExtraBody(payload, _options);
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/chat")
        {
            Content = ProviderSupport.JsonContent(payload),
        };
        ProviderSupport.ApplyAuth(httpRequest, ApiKey, _options, "Authorization", "Bearer");
        ProviderSupport.ApplyExtraHeaders(httpRequest, _options);
        return httpRequest;
    }

    private static IReadOnlyList<LLMToolCall>? ReadToolCalls(JsonElement message, ref int index)
    {
        if (!message.TryGetProperty("tool_calls", out var calls) ||
            calls.ValueKind != JsonValueKind.Array ||
            calls.GetArrayLength() == 0)
        {
            return null;
        }
        var result = new List<LLMToolCall>();
        foreach (var call in calls.EnumerateArray())
        {
            if (!call.TryGetProperty("function", out var function) || function.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            index++;
            result.Add(new LLMToolCall(
                ProviderSupport.GetString(call, "id") ?? $"ollama-{index}",
                ProviderSupport.GetString(function, "name") ?? "",
                function.TryGetProperty("arguments", out var arguments)
                    ? arguments.ValueKind == JsonValueKind.String ? arguments.GetString() ?? "{}" : arguments.GetRawText()
                    : "{}"));
        }
        return result.Count == 0 ? null : result;
    }

    private static LLMUsage? ReadUsage(JsonElement root)
    {
        var prompt = ProviderSupport.GetLong(root, "prompt_eval_count");
        var completion = ProviderSupport.GetLong(root, "eval_count");
        return prompt is null && completion is null ? null : new LLMUsage(prompt, completion);
    }

    private static (List<LLMStreamEvent> Events, LLMUsage? Usage, bool Done) ParseStreamLine(
        string line,
        ref int callIndex)
    {
        var events = new List<LLMStreamEvent>();
        using var document = ProviderSupport.ParseJson(ProviderName, line);
        var root = document.RootElement;
        if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
        {
            var text = ProviderSupport.GetString(message, "content");
            if (!string.IsNullOrEmpty(text))
            {
                events.Add(new LLMStreamEvent(Text: text));
            }
            var calls = ReadToolCalls(message, ref callIndex);
            if (calls is not null)
            {
                foreach (var call in calls)
                {
                    events.Add(new LLMStreamEvent(ToolCall: call));
                }
            }
        }
        var done = root.TryGetProperty("done", out var doneElement) && doneElement.ValueKind == JsonValueKind.True;
        return (events, ReadUsage(root), done);
    }
}
