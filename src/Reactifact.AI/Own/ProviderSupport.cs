using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Reactifact.AI;

internal static class ProviderSupport
{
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

    public static void SetBearer(HttpRequestMessage request, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }
}
