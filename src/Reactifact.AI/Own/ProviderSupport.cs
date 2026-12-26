using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

internal static class ProviderSupport
{
    /// <summary>
    /// Shared fallback client for providers built without an injected
    /// <see cref="HttpClient"/>. Reusing one handler avoids socket exhaustion
    /// and lets pooled connections rotate via <see cref="SocketsHttpHandler.PooledConnectionLifetime"/>.
    /// </summary>
    public static HttpClient SharedHttpClient { get; } = CreateSharedHttpClient();

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(100),
        };
    }

    public static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload, JsonDefaults.Options), Encoding.UTF8, "application/json");

    public static LLMProviderException StatusError(string provider, HttpResponseMessage response, string body)
    {
        var code = (int)response.StatusCode;
        var retryable = code == 429 || code >= 500;
        return new LLMProviderException(
            $"{provider} returned {code} {response.ReasonPhrase}: {body}",
            code,
            retryable,
            body);
    }

    public static JsonDocument ParseJson(string provider, string body, int? statusCode = null)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new LLMProviderException(
                $"{provider} returned invalid JSON: {ex.Message}", statusCode, false, body, ex);
        }
    }

    public static JsonElement SchemaElement(string provider, string schema, string toolName)
    {
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(schema) ? "{\"type\":\"object\",\"properties\":{}}" : schema);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new LLMProviderException(
                $"{provider}: tool '{toolName}' has an invalid ParametersSchema: {ex.Message}", innerException: ex);
        }
    }

    public static JsonElement ArgumentsElement(string argumentsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return JsonDocument.Parse("{}").RootElement.Clone();
            }
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    public static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static long? GetLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var parsed)
            ? parsed
            : null;

    public static string RawOrString(JsonElement element, string property, string fallback = "{}")
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return fallback;
        }
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : value.GetRawText();
    }

    public static LLMUsage? ReadOpenAiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        long? cached = null;
        if (usage.TryGetProperty("prompt_tokens_details", out var details) &&
            details.ValueKind == JsonValueKind.Object)
        {
            cached = GetLong(details, "cached_tokens");
        }
        return new LLMUsage(
            GetLong(usage, "prompt_tokens"),
            GetLong(usage, "completion_tokens"),
            cached);
    }

    public static void SetBearer(HttpRequestMessage request, string? apiKey) =>
        ApplyAuth(request, apiKey, null, "Authorization", "Bearer");

    public static void ApplyAuth(
        HttpRequestMessage request,
        string? apiKey,
        LLMHttpOptions? options,
        string defaultHeader,
        string? defaultScheme)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }
        var header = string.IsNullOrWhiteSpace(options?.AuthHeader)
            ? defaultHeader
            : options!.AuthHeader!;
        var scheme = options?.RawKey == true
            ? null
            : options?.AuthScheme ?? defaultScheme;
        if (scheme is { Length: 0 })
        {
            scheme = null;
        }
        var value = string.IsNullOrWhiteSpace(scheme) ? apiKey : scheme + " " + apiKey;
        if (string.Equals(header, "Authorization", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(value);
        }
        else
        {
            request.Headers.TryAddWithoutValidation(header, value);
        }
    }

    public static void ApplyExtraHeaders(HttpRequestMessage request, LLMHttpOptions? options)
    {
        if (options is null)
        {
            return;
        }
        foreach (var pair in options.ExtraHeaders)
        {
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
    }

    public static void ApplyExtraBody(Dictionary<string, object?> payload, LLMHttpOptions? options)
    {
        if (options is null)
        {
            return;
        }
        foreach (var pair in options.ExtraBody)
        {
            payload[pair.Key] = pair.Value;
        }
    }

    public static string NormalizeBaseUrl(string baseUrl, string versionSuffix)
    {
        var trimmed = baseUrl.TrimEnd('/');
        return trimmed.EndsWith(versionSuffix, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + versionSuffix;
    }
}
