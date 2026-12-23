using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Reactifact.AI;

/// <summary>
/// Minimal provider wrapper for OpenAI-compatible <c>/chat/completions</c>
/// endpoints (OpenAI, DeepSeek, Groq, Mistral, Ollama-compatible servers, ...).
/// Supports text chat with usage reporting; tool calling is not implemented —
/// use Microsoft.Extensions.AI provider packages for tools/streaming providers.
/// </summary>
public sealed class OpenAICompatibleChatClient(HttpClient http, string model, string baseUrl, string? apiKey = null)
    : IChatClient
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>Default model name used when <see cref="ChatOptions.ModelId"/> is not set.</summary>
    public string Model { get; } = !string.IsNullOrWhiteSpace(model)
        ? model
        : throw new ArgumentException("model must be non-empty", nameof(model));

    /// <summary>Base URL including API prefix, for example <c>https://api.openai.com/v1</c>.</summary>
    public string BaseUrl { get; } = !string.IsNullOrWhiteSpace(baseUrl)
        ? baseUrl.TrimEnd('/')
        : throw new ArgumentException("baseUrl must be non-empty", nameof(baseUrl));

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (options?.Tools is { Count: > 0 })
        {
            throw new NotSupportedException(
                "OpenAICompatibleChatClient supports text chat only; use a Microsoft.Extensions.AI provider package for tool calling.");
        }
        var payload = new Dictionary<string, object?>
        {
            ["model"] = options?.ModelId ?? Model,
            ["messages"] = messages.Select(message => new Dictionary<string, object?>
            {
                ["role"] = message.Role.Value,
                ["content"] = message.Text,
            }).ToArray(),
        };
        if (options?.Temperature is { } temperature)
        {
            payload["temperature"] = temperature;
        }
        if (options?.MaxOutputTokens is { } maxTokens)
        {
            payload["max_tokens"] = maxTokens;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"provider returned {(int)response.StatusCode} {response.ReasonPhrase}: {body}",
                null,
                response.StatusCode);
        }
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var choices = root.TryGetProperty("choices", out var choicesElement) &&
                      choicesElement.ValueKind == JsonValueKind.Array &&
                      choicesElement.GetArrayLength() > 0
            ? choicesElement
            : throw new InvalidOperationException("provider response has no choices: " + body);
        var message = choices[0].GetProperty("message");
        var text = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : null;
        var responseModel = root.TryGetProperty("model", out var modelElement) && modelElement.ValueKind == JsonValueKind.String
            ? modelElement.GetString()
            : options?.ModelId ?? Model;
        UsageDetails? usage = null;
        if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            usage = new UsageDetails
            {
                InputTokenCount = TryGetLong(usageElement, "prompt_tokens"),
                OutputTokenCount = TryGetLong(usageElement, "completion_tokens"),
            };
        }
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text ?? ""))
        {
            ModelId = responseModel,
            Usage = usage,
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(IChatClient) ? this : null;

    /// <summary>Does not dispose the injected <see cref="HttpClient"/> (owned by the caller).</summary>
    public void Dispose()
    {
    }

    private static long? TryGetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var parsed)
            ? parsed
            : null;
}
