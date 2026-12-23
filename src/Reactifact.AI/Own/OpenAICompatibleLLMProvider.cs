using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned provider for OpenAI-compatible <c>/chat/completions</c>
/// endpoints: text, tool calls, streaming SSE, token usage and structured
/// errors. Works with OpenAI, DeepSeek, Groq, Mistral, Together and compatible
/// local servers.
/// </summary>
public sealed class OpenAICompatibleLLMProvider : ILLMProvider
{
    private const string ProviderName = "OpenAI-compatible provider";
    private readonly HttpClient _http;
    private readonly LLMHttpOptions? _options;

    /// <summary>Creates a provider over an injected <see cref="HttpClient"/>.</summary>
    /// <param name="http">HTTP client used for requests; owned by the caller.</param>
    /// <param name="model">Default model id when <see cref="LLMRequest.Model"/> is null.</param>
    /// <param name="baseUrl">Base URL including API prefix, for example <c>https://api.openai.com/v1</c>.</param>
    /// <param name="apiKey">Optional bearer API key.</param>
    /// <param name="options">Optional HTTP/auth/body options.</param>
    public OpenAICompatibleLLMProvider(
        HttpClient http,
        string model,
        string baseUrl,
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

    /// <summary>Base URL including API prefix.</summary>
    public string BaseUrl { get; }

    /// <summary>Optional bearer API key.</summary>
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
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            throw new LLMProviderException(ProviderName + " response has no choices: " + body, responseBody: body);
        }
        var choice = choices[0];
        if (!choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            throw new LLMProviderException(ProviderName + " response has no message: " + body, responseBody: body);
        }
        var content = ProviderSupport.GetString(message, "content");
        var reasoning = ProviderSupport.GetString(message, "reasoning_content")
                        ?? ProviderSupport.GetString(message, "reasoning");
        var calls = ReadToolCalls(message);
        var assistant = LLMMessage.Assistant(content, calls);
        return new LLMResponse
        {
            Message = assistant,
            Model = ProviderSupport.GetString(root, "model") ?? request.Model ?? Model,
            Usage = ProviderSupport.ReadOpenAiUsage(root),
            FinishReason = ProviderSupport.GetString(choice, "finish_reason"),
            Reasoning = reasoning,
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
        var state = new StreamState();
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }
            if (line.Length == 0 || line.StartsWith(':'))
            {
                continue;
            }
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            var data = line[5..].Trim();
            if (data == "[DONE]")
            {
                break;
            }
            var events = ParseStreamData(data, state);
            foreach (var streamEvent in events)
            {
                yield return streamEvent;
            }
        }
        foreach (var call in state.ToolCalls())
        {
            yield return new LLMStreamEvent(ToolCall: call);
        }
        yield return new LLMStreamEvent(
            Usage: state.Usage,
            Completed: true,
            Model: state.Model,
            FinishReason: state.FinishReason);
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
                            ["content"] = message.ToolCalls is { Count: > 0 } ? message.Content : message.Content ?? "",
                        };
                        if (message.ToolCalls is { Count: > 0 })
                        {
                            entry["tool_calls"] = message.ToolCalls.Select(call => new Dictionary<string, object?>
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new Dictionary<string, object?>
                                {
                                    ["name"] = call.Name,
                                    ["arguments"] = call.ArgumentsJson,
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
                            ["tool_call_id"] = message.ToolCallId ?? "",
                            ["content"] = message.Content ?? "",
                        };
                        if (!string.IsNullOrWhiteSpace(message.Name))
                        {
                            entry["name"] = message.Name;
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
        if (request.Temperature is { } temperature)
        {
            payload["temperature"] = temperature;
        }
        if (request.MaxOutputTokens is { } maxTokens)
        {
            payload["max_tokens"] = maxTokens;
        }
        if (request.ResponseFormat is { } responseFormat)
        {
            payload["response_format"] = responseFormat;
        }
        if (stream)
        {
            payload["stream"] = true;
            payload["stream_options"] = new Dictionary<string, object?> { ["include_usage"] = true };
        }
        ProviderSupport.ApplyExtraBody(payload, _options);
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/chat/completions")
        {
            Content = ProviderSupport.JsonContent(payload),
        };
        ProviderSupport.ApplyAuth(httpRequest, ApiKey, _options, "Authorization", "Bearer");
        ProviderSupport.ApplyExtraHeaders(httpRequest, _options);
        return httpRequest;
    }

    private static IReadOnlyList<LLMToolCall>? ReadToolCalls(JsonElement message)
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
            var function = call.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object
                ? fn
                : default;
            if (function.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            result.Add(new LLMToolCall(
                ProviderSupport.GetString(call, "id") ?? $"call-{result.Count + 1}",
                ProviderSupport.GetString(function, "name") ?? "",
                ProviderSupport.RawOrString(function, "arguments")));
        }
        return result.Count == 0 ? null : result;
    }

    private static List<LLMStreamEvent> ParseStreamData(string data, StreamState state)
    {
        var events = new List<LLMStreamEvent>();
        using var document = ProviderSupport.ParseJson(ProviderName, data);
        var root = document.RootElement;
        var usage = ProviderSupport.ReadOpenAiUsage(root);
        if (usage is not null)
        {
            state.Usage = usage;
        }
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return events;
        }
        var choice = choices[0];
        if (ProviderSupport.GetString(root, "model") is { Length: > 0 } model)
        {
            state.Model = model;
        }
        state.FinishReason = ProviderSupport.GetString(choice, "finish_reason") ?? state.FinishReason;
        if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
        {
            return events;
        }
        var reasoning = ProviderSupport.GetString(delta, "reasoning_content")
                        ?? ProviderSupport.GetString(delta, "reasoning");
        if (!string.IsNullOrEmpty(reasoning))
        {
            events.Add(new LLMStreamEvent(Reasoning: reasoning));
        }
        var content = ProviderSupport.GetString(delta, "content");
        if (!string.IsNullOrEmpty(content))
        {
            events.Add(new LLMStreamEvent(Text: content));
        }
        if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var toolCall in toolCalls.EnumerateArray())
            {
                var index = 0;
                if (toolCall.TryGetProperty("index", out var indexElement) &&
                    indexElement.ValueKind == JsonValueKind.Number &&
                    indexElement.TryGetInt32(out var parsedIndex))
                {
                    index = parsedIndex;
                }
                var slot = state.GetSlot(index);
                if (ProviderSupport.GetString(toolCall, "id") is { Length: > 0 } id)
                {
                    slot.Id = id;
                }
                if (toolCall.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
                {
                    if (ProviderSupport.GetString(function, "name") is { Length: > 0 } name)
                    {
                        slot.Name.Append(name);
                    }
                    if (ProviderSupport.GetString(function, "arguments") is { Length: > 0 } arguments)
                    {
                        slot.Arguments.Append(arguments);
                    }
                }
            }
        }
        return events;
    }

    private sealed class StreamState
    {
        private readonly SortedDictionary<int, Slot> _slots = [];

        public LLMUsage? Usage { get; set; }

        public string? Model { get; set; }

        public string? FinishReason { get; set; }

        public Slot GetSlot(int index)
        {
            if (!_slots.TryGetValue(index, out var slot))
            {
                slot = new Slot();
                _slots[index] = slot;
            }
            return slot;
        }

        public IReadOnlyList<LLMToolCall> ToolCalls() => _slots.Values
            .Where(slot => slot.Name.Length > 0)
            .Select((slot, index) => new LLMToolCall(
                slot.Id.Length > 0 ? slot.Id : $"call-{index + 1}",
                slot.Name.ToString(),
                slot.Arguments.Length > 0 ? slot.Arguments.ToString() : "{}"))
            .ToArray();

        public sealed class Slot
        {
            public string Id { get; set; } = "";
            public StringBuilder Name { get; } = new();
            public StringBuilder Arguments { get; } = new();
        }
    }
}
