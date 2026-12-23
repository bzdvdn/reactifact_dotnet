using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>
/// Framework-owned provider for the Google Gemini REST API: text, function
/// calling, streaming SSE, usage metadata and structured errors.
/// </summary>
public sealed class GeminiLLMProvider : ILLMProvider
{
    private const string ProviderName = "Gemini provider";
    private readonly HttpClient _http;
    private readonly LLMHttpOptions? _options;

    /// <summary>Creates a provider over an injected <see cref="HttpClient"/>.</summary>
    /// <param name="http">HTTP client used for requests; owned by the caller.</param>
    /// <param name="model">Default model id when <see cref="LLMRequest.Model"/> is null.</param>
    /// <param name="baseUrl">API base URL (default <c>https://generativelanguage.googleapis.com</c>).</param>
    /// <param name="apiKey">Google AI API key appended as the <c>key</c> query parameter.</param>
    /// <param name="options">Optional HTTP/header options.</param>
    public GeminiLLMProvider(
        HttpClient http,
        string model,
        string baseUrl = "https://generativelanguage.googleapis.com",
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

    /// <summary>API base URL.</summary>
    public string BaseUrl { get; }

    /// <summary>Optional Google AI API key.</summary>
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
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        var calls = new List<LLMToolCall>();
        string? finishReason = null;
        if (root.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            finishReason = ProviderSupport.GetString(candidate, "finishReason");
            if (candidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (ProviderSupport.GetString(part, "text") is { Length: > 0 } partText)
                    {
                        if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                        {
                            reasoning.Append(partText);
                        }
                        else
                        {
                            text.Append(partText);
                        }
                    }
                    if (part.TryGetProperty("functionCall", out var call) && call.ValueKind == JsonValueKind.Object)
                    {
                        calls.Add(new LLMToolCall(
                            ProviderSupport.GetString(call, "id") ?? $"gemini-{calls.Count + 1}",
                            ProviderSupport.GetString(call, "name") ?? "",
                            call.TryGetProperty("args", out var args) ? args.GetRawText() : "{}"));
                    }
                }
            }
        }
        return new LLMResponse
        {
            Message = LLMMessage.Assistant(text.Length > 0 ? text.ToString() : null, calls.Count > 0 ? calls : null),
            Model = ProviderSupport.GetString(root, "modelVersion") ?? request.Model ?? Model,
            Usage = ReadUsage(root),
            FinishReason = finishReason,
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
        LLMUsage? usage = null;
        var callIndex = 0;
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
            if (data.Length == 0 || data == "[DONE]")
            {
                if (data == "[DONE]")
                {
                    break;
                }
                continue;
            }
            var parsed = ParseStreamData(data, ref callIndex);
            usage = parsed.Usage ?? usage;
            foreach (var streamEvent in parsed.Events)
            {
                yield return streamEvent;
            }
        }
        yield return new LLMStreamEvent(Usage: usage, Completed: true);
    }

    private HttpRequestMessage BuildRequest(LLMRequest request, bool stream)
    {
        var model = request.Model ?? Model;
        var name = model.StartsWith("models/", StringComparison.Ordinal) ? model : "models/" + model;
        var baseUrl = BaseUrl.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase)
            ? BaseUrl
            : BaseUrl + "/v1beta";
        var path = stream
            ? $"{baseUrl}/{name}:streamGenerateContent?alt=sse"
            : $"{baseUrl}/{name}:generateContent";
        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            path += (stream ? "&" : "?") + "key=" + Uri.EscapeDataString(ApiKey);
        }
        var systemParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            systemParts.Add(request.SystemPrompt);
        }
        var contents = new List<Dictionary<string, object?>>();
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
                    contents.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "user",
                        ["parts"] = new List<Dictionary<string, object?>>
                        {
                            new() { ["text"] = message.Content ?? "" },
                        },
                    });
                    break;
                case LLMRole.Assistant:
                    {
                        var parts = new List<Dictionary<string, object?>>();
                        if (!string.IsNullOrEmpty(message.Content))
                        {
                            parts.Add(new Dictionary<string, object?> { ["text"] = message.Content });
                        }
                        if (message.ToolCalls is { Count: > 0 })
                        {
                            foreach (var call in message.ToolCalls)
                            {
                                parts.Add(new Dictionary<string, object?>
                                {
                                    ["functionCall"] = new Dictionary<string, object?>
                                    {
                                        ["name"] = call.Name,
                                        ["args"] = ProviderSupport.ArgumentsElement(call.ArgumentsJson),
                                    },
                                });
                            }
                        }
                        contents.Add(new Dictionary<string, object?>
                        {
                            ["role"] = "model",
                            ["parts"] = parts,
                        });
                        break;
                    }
                case LLMRole.Tool:
                    {
                        object response;
                        var raw = message.Content ?? "";
                        try
                        {
                            using var document = JsonDocument.Parse(raw);
                            response = document.RootElement.Clone();
                        }
                        catch (JsonException)
                        {
                            response = new Dictionary<string, object?> { ["result"] = raw };
                        }
                        contents.Add(new Dictionary<string, object?>
                        {
                            ["role"] = "user",
                            ["parts"] = new List<Dictionary<string, object?>>
                            {
                                new()
                                {
                                    ["functionResponse"] = new Dictionary<string, object?>
                                    {
                                        ["name"] = message.Name ?? "",
                                        ["response"] = response,
                                    },
                                },
                            },
                        });
                        break;
                    }
            }
        }
        var payload = new Dictionary<string, object?>
        {
            ["contents"] = contents,
        };
        if (systemParts.Count > 0)
        {
            payload["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = systemParts.Select(text => new Dictionary<string, object?> { ["text"] = text }).ToArray(),
            };
        }
        if (request.Tools.Count > 0)
        {
            payload["tools"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["functionDeclarations"] = request.Tools.Select(tool => new Dictionary<string, object?>
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = ProviderSupport.SchemaElement(ProviderName, tool.ParametersSchema, tool.Name),
                    }).ToArray(),
                },
            };
        }
        var generationConfig = new Dictionary<string, object?>();
        if (request.Temperature is { } temperature)
        {
            generationConfig["temperature"] = temperature;
        }
        if (request.MaxOutputTokens is { } maxTokens)
        {
            generationConfig["maxOutputTokens"] = maxTokens;
        }
        if (request.ResponseFormat is { } responseFormat && responseFormat.ValueKind == JsonValueKind.Object)
        {
            generationConfig["response_mime_type"] = "application/json";
            JsonElement? schema = null;
            if (responseFormat.TryGetProperty("json_schema", out var wrapped) &&
                wrapped.ValueKind == JsonValueKind.Object &&
                wrapped.TryGetProperty("schema", out var wrappedSchema))
            {
                schema = wrappedSchema.Clone();
            }
            else if (responseFormat.TryGetProperty("schema", out var direct))
            {
                schema = direct.Clone();
            }
            if (schema is not null)
            {
                generationConfig["responseSchema"] = schema.Value;
            }
        }
        if (generationConfig.Count > 0)
        {
            payload["generationConfig"] = generationConfig;
        }
        ProviderSupport.ApplyExtraBody(payload, _options);
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = ProviderSupport.JsonContent(payload),
        };
        ProviderSupport.ApplyExtraHeaders(httpRequest, _options);
        return httpRequest;
    }

    private static LLMUsage? ReadUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        return new LLMUsage(
            ProviderSupport.GetLong(usage, "promptTokenCount"),
            ProviderSupport.GetLong(usage, "candidatesTokenCount"),
            ProviderSupport.GetLong(usage, "cachedContentTokenCount"));
    }

    private static (List<LLMStreamEvent> Events, LLMUsage? Usage) ParseStreamData(string data, ref int callIndex)
    {
        var events = new List<LLMStreamEvent>();
        using var document = ProviderSupport.ParseJson(ProviderName, data);
        var root = document.RootElement;
        var usage = ReadUsage(root);
        if (root.TryGetProperty("candidates", out var candidates) &&
            candidates.ValueKind == JsonValueKind.Array &&
            candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts) &&
                parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (ProviderSupport.GetString(part, "text") is { Length: > 0 } text)
                    {
                        if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                        {
                            events.Add(new LLMStreamEvent(Reasoning: text));
                        }
                        else
                        {
                            events.Add(new LLMStreamEvent(Text: text));
                        }
                    }
                    if (part.TryGetProperty("functionCall", out var call) && call.ValueKind == JsonValueKind.Object)
                    {
                        callIndex++;
                        events.Add(new LLMStreamEvent(ToolCall: new LLMToolCall(
                            ProviderSupport.GetString(call, "id") ?? $"gemini-{callIndex}",
                            ProviderSupport.GetString(call, "name") ?? "",
                            call.TryGetProperty("args", out var args) ? args.GetRawText() : "{}")));
                    }
                }
            }
        }
        return (events, usage);
    }
}
