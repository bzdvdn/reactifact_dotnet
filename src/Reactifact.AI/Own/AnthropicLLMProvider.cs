using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned provider for the Anthropic Messages API: text, tool use,
/// streaming SSE, token usage and structured errors.
/// </summary>
public sealed class AnthropicLLMProvider : ILLMProvider
{
    private const string ProviderName = "Anthropic provider";
    private readonly HttpClient _http;
    private readonly LLMHttpOptions? _options;

    /// <summary>Creates a provider over an injected <see cref="HttpClient"/>.</summary>
    /// <param name="http">HTTP client used for requests; owned by the caller.</param>
    /// <param name="model">Default model id when <see cref="LLMRequest.Model"/> is null.</param>
    /// <param name="baseUrl">API base URL (default <c>https://api.anthropic.com</c>).</param>
    /// <param name="apiKey">Anthropic API key sent in the <c>x-api-key</c> header.</param>
    /// <param name="version">Anthropic API version header (default <c>2023-06-01</c>).</param>
    /// <param name="options">Optional HTTP/auth/body options.</param>
    public AnthropicLLMProvider(
        HttpClient http,
        string model,
        string baseUrl = "https://api.anthropic.com",
        string? apiKey = null,
        string version = "2023-06-01",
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
        Version = !string.IsNullOrWhiteSpace(version)
            ? version
            : throw new ArgumentException("version must be non-empty", nameof(version));
    }

    /// <summary>Default model id used when a request does not set one.</summary>
    public string Model { get; }

    /// <summary>API base URL.</summary>
    public string BaseUrl { get; }

    /// <summary>Optional Anthropic API key.</summary>
    public string? ApiKey { get; }

    /// <summary>Anthropic API version header value.</summary>
    public string Version { get; }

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
        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        var toolCalls = new List<LLMToolCall>();
        var schema = ResponseSchema(request);
        string? structuredText = null;
        if (root.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in blocks.EnumerateArray())
            {
                var type = ProviderSupport.GetString(block, "type");
                if (type == "text")
                {
                    content.Append(ProviderSupport.GetString(block, "text") ?? "");
                }
                else if (type == "thinking")
                {
                    reasoning.Append(ProviderSupport.GetString(block, "thinking") ?? "");
                }
                else if (type == "tool_use")
                {
                    var name = ProviderSupport.GetString(block, "name") ?? "";
                    var inputRaw = block.TryGetProperty("input", out var input) ? input.GetRawText() : "{}";
                    if (schema is not null && string.Equals(name, schema.Value.Name, StringComparison.Ordinal))
                    {
                        structuredText = inputRaw;
                    }
                    else
                    {
                        toolCalls.Add(new LLMToolCall(
                            ProviderSupport.GetString(block, "id") ?? $"toolu-{toolCalls.Count + 1}",
                            name,
                            inputRaw));
                    }
                }
            }
        }
        var text = structuredText ?? (content.Length > 0 ? content.ToString() : null);
        return new LLMResponse
        {
            Message = LLMMessage.Assistant(text, toolCalls.Count > 0 ? toolCalls : null),
            Model = ProviderSupport.GetString(root, "model") ?? request.Model ?? Model,
            Usage = ReadUsage(root),
            FinishReason = ProviderSupport.GetString(root, "stop_reason"),
            Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null,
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
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            var data = line[5..].Trim();
            if (data.Length == 0)
            {
                continue;
            }
            var events = ParseStreamData(data, state);
            foreach (var streamEvent in events)
            {
                yield return streamEvent;
            }
            if (state.Done)
            {
                break;
            }
        }
        foreach (var call in state.ToolCalls())
        {
            yield return new LLMStreamEvent(ToolCall: call);
        }
        yield return new LLMStreamEvent(Usage: state.Usage, Completed: true, Model: state.Model);
    }

    private HttpRequestMessage BuildRequest(LLMRequest request, bool stream)
    {
        var systemParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            systemParts.Add(request.SystemPrompt);
        }
        var messages = new List<Dictionary<string, object?>>();
        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LLMRole.System:
                    if (!string.IsNullOrEmpty(message.Content))
                    {
                        systemParts.Add(message.Content);
                    }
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
                        var blocks = new List<Dictionary<string, object?>>();
                        if (!string.IsNullOrEmpty(message.Content))
                        {
                            blocks.Add(new Dictionary<string, object?>
                            {
                                ["type"] = "text",
                                ["text"] = message.Content,
                            });
                        }
                        if (message.ToolCalls is { Count: > 0 })
                        {
                            foreach (var call in message.ToolCalls)
                            {
                                blocks.Add(new Dictionary<string, object?>
                                {
                                    ["type"] = "tool_use",
                                    ["id"] = call.Id,
                                    ["name"] = call.Name,
                                    ["input"] = ProviderSupport.ArgumentsElement(call.ArgumentsJson),
                                });
                            }
                        }
                        messages.Add(new Dictionary<string, object?>
                        {
                            ["role"] = "assistant",
                            ["content"] = blocks.Count > 0 ? blocks : message.Content ?? "",
                        });
                        break;
                    }
                case LLMRole.Tool:
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["content"] = new List<Dictionary<string, object?>>
                        {
                            new()
                            {
                                ["type"] = "tool_result",
                                ["tool_use_id"] = message.ToolCallId ?? "",
                                ["content"] = message.Content ?? "",
                            },
                        },
                    });
                    break;
            }
        }
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model ?? Model,
            ["max_tokens"] = request.MaxOutputTokens ?? 1024,
            ["messages"] = messages,
        };
        if (systemParts.Count > 0)
        {
            payload["system"] = string.Join("\n\n", systemParts);
        }
        var schema = ResponseSchema(request);
        if (request.Tools.Count > 0 || schema is not null)
        {
            var toolPayload = request.Tools.Select(tool => new Dictionary<string, object?>
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = ProviderSupport.SchemaElement(ProviderName, tool.ParametersSchema, tool.Name),
            }).ToList();
            if (schema is not null)
            {
                toolPayload.Add(new Dictionary<string, object?>
                {
                    ["name"] = schema.Value.Name,
                    ["description"] = "Return the structured response matching the schema.",
                    ["input_schema"] = schema.Value.Schema,
                });
                payload["tool_choice"] = new Dictionary<string, object?>
                {
                    ["type"] = "tool",
                    ["name"] = schema.Value.Name,
                };
            }
            payload["tools"] = toolPayload;
        }
        if (request.Temperature is { } temperature)
        {
            payload["temperature"] = temperature;
        }
        if (stream)
        {
            payload["stream"] = true;
        }
        ProviderSupport.ApplyExtraBody(payload, _options);
        var endpoint = ProviderSupport.NormalizeBaseUrl(BaseUrl, "/v1") + "/messages";
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = ProviderSupport.JsonContent(payload),
        };
        ProviderSupport.ApplyAuth(httpRequest, ApiKey, _options, "x-api-key", null);
        httpRequest.Headers.TryAddWithoutValidation("anthropic-version", Version);
        ProviderSupport.ApplyExtraHeaders(httpRequest, _options);
        return httpRequest;
    }

    private static (string Name, JsonElement Schema)? ResponseSchema(LLMRequest request)
    {
        if (request.ResponseFormat is not { } format || format.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var name = "structured_response";
        JsonElement? schema = null;
        if (format.TryGetProperty("json_schema", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object)
        {
            name = ProviderSupport.GetString(wrapped, "name") ?? name;
            if (wrapped.TryGetProperty("schema", out var wrappedSchema))
            {
                schema = wrappedSchema.Clone();
            }
        }
        else if (format.TryGetProperty("schema", out var direct))
        {
            schema = direct.Clone();
        }
        return schema is null ? null : (name, schema.Value);
    }

    private static LLMUsage? ReadUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return new LLMUsage(
            ProviderSupport.GetLong(usage, "input_tokens"),
            ProviderSupport.GetLong(usage, "output_tokens"),
            ProviderSupport.GetLong(usage, "cache_read_input_tokens"));
    }

    private static List<LLMStreamEvent> ParseStreamData(string data, StreamState state)
    {
        var events = new List<LLMStreamEvent>();
        using var document = ProviderSupport.ParseJson(ProviderName, data);
        var root = document.RootElement;
        var type = ProviderSupport.GetString(root, "type");
        switch (type)
        {
            case "message_start":
                if (root.TryGetProperty("message", out var message))
                {
                    state.Model = ProviderSupport.GetString(message, "model");
                    state.Usage = ReadUsage(message) ?? state.Usage;
                }
                break;
            case "content_block_start":
                if (ProviderSupport.GetLong(root, "index") is { } startIndex &&
                    root.TryGetProperty("content_block", out var block) &&
                    ProviderSupport.GetString(block, "type") == "tool_use")
                {
                    state.StartTool(
                        (int)startIndex,
                        ProviderSupport.GetString(block, "id") ?? $"toolu-{state.SlotCount + 1}",
                        ProviderSupport.GetString(block, "name") ?? "");
                }
                break;
            case "content_block_delta":
                if (root.TryGetProperty("delta", out var delta))
                {
                    var deltaType = ProviderSupport.GetString(delta, "type");
                    if (deltaType == "text_delta")
                    {
                        var text = ProviderSupport.GetString(delta, "text");
                        if (!string.IsNullOrEmpty(text))
                        {
                            events.Add(new LLMStreamEvent(Text: text));
                        }
                    }
                    else if (deltaType == "thinking_delta")
                    {
                        var thinking = ProviderSupport.GetString(delta, "thinking");
                        if (!string.IsNullOrEmpty(thinking))
                        {
                            events.Add(new LLMStreamEvent(Reasoning: thinking));
                        }
                    }
                    else if (deltaType == "input_json_delta" &&
                             ProviderSupport.GetLong(root, "index") is { } deltaIndex)
                    {
                        state.AppendArguments((int)deltaIndex, ProviderSupport.GetString(delta, "partial_json") ?? "");
                    }
                }
                break;
            case "message_delta":
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    var output = ProviderSupport.GetLong(usage, "output_tokens");
                    if (state.Usage is { } current)
                    {
                        state.Usage = current with { CompletionTokens = output ?? current.CompletionTokens };
                    }
                    else
                    {
                        state.Usage = new LLMUsage(null, output);
                    }
                }
                break;
            case "message_stop":
                state.Done = true;
                break;
        }
        return events;
    }

    private sealed class StreamState
    {
        private readonly SortedDictionary<int, Slot> _slots = [];

        public LLMUsage? Usage { get; set; }

        public string? Model { get; set; }

        public bool Done { get; set; }

        public int SlotCount => _slots.Count;

        public void StartTool(int index, string id, string name)
        {
            _slots[index] = new Slot { Id = id, Name = name };
        }

        public void AppendArguments(int index, string fragment)
        {
            if (_slots.TryGetValue(index, out var slot))
            {
                slot.Arguments.Append(fragment);
            }
        }

        public IReadOnlyList<LLMToolCall> ToolCalls() => _slots.Values
            .Where(slot => slot.Name.Length > 0)
            .Select(slot => new LLMToolCall(
                slot.Id,
                slot.Name,
                slot.Arguments.Length > 0 ? slot.Arguments.ToString() : "{}"))
            .ToArray();

        private sealed class Slot
        {
            public string Id { get; init; } = "";
            public string Name { get; init; } = "";
            public StringBuilder Arguments { get; } = new();
        }
    }
}
