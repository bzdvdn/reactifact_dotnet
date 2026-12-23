using System.Text.Json;

namespace Reactifact.AI;

/// <summary>Helpers for requesting and parsing typed JSON values from an <see cref="ILLMProvider"/>.</summary>
public static class StructuredLLM
{
    /// <summary>
    /// Calls the provider, asks for JSON matching <typeparamref name="T"/> and
    /// deserializes the response. Invalid JSON is retried up to
    /// <paramref name="maxAttempts"/> times before throwing
    /// <see cref="LLMStructuredOutputException"/>.
    /// </summary>
    public static async ValueTask<T> CompleteAsync<T>(
        ILLMProvider provider,
        LLMRequest request,
        string? instructions = null,
        int maxAttempts = 2,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);
        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "maxAttempts must be at least 1");
        }
        var observed = provider.WithTracing();
        var schema = LLMToolSchema.BuildTypeSchema(typeof(T));
        using var schemaDocument = JsonDocument.Parse(schema);
        var responseFormat = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["type"] = "json_schema",
            ["json_schema"] = new Dictionary<string, object?>
            {
                ["name"] = typeof(T).Name,
                ["schema"] = schemaDocument.RootElement.Clone(),
            },
        }, JsonDefaults.Options);
        var system = string.Join("\n\n", new[]
        {
            request.SystemPrompt,
            instructions,
            "Respond with a single valid JSON value and nothing else (no prose, no markdown fences).",
            "Expected JSON schema: " + schema,
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var lastText = "";
        Exception? lastError = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var adjusted = request with
            {
                SystemPrompt = system,
                Temperature = request.Temperature ?? 0,
                ResponseFormat = request.ResponseFormat ?? responseFormat,
            };
            var response = await observed.CompleteAsync(adjusted, cancellationToken).ConfigureAwait(false);
            lastText = response.Message.Content ?? "";
            try
            {
                var value = Parse<T>(lastText);
                return value;
            }
            catch (Exception ex) when (ex is JsonException or LLMStructuredOutputException)
            {
                lastError = ex;
            }
        }
        throw new LLMStructuredOutputException(
            $"LLM response could not be parsed as {typeof(T).Name} after {maxAttempts} attempt(s)",
            lastText,
            lastError);
    }

    /// <summary>Extracts and deserializes the first JSON object/array from model text.</summary>
    public static T Parse<T>(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var json = ExtractJson(text);
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, JsonDefaults.Options);
            if (value is null)
            {
                throw new LLMStructuredOutputException(
                    $"LLM JSON response deserialized to null for {typeof(T).Name}", text);
            }
            return value;
        }
        catch (JsonException ex)
        {
            throw new LLMStructuredOutputException(
                $"LLM JSON response is not valid {typeof(T).Name}: {ex.Message}", text, ex);
        }
    }

    private static string ExtractJson(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = trimmed.IndexOf('\n');
            if (firstLineEnd >= 0)
            {
                trimmed = trimmed[(firstLineEnd + 1)..];
            }
            var fence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
            {
                trimmed = trimmed[..fence];
            }
            trimmed = trimmed.Trim();
        }
        var start = trimmed.IndexOfAny(['{', '[']);
        if (start < 0)
        {
            throw new LLMStructuredOutputException("LLM response contains no JSON value", text);
        }
        var end = trimmed.LastIndexOfAny(['}', ']']);
        if (end < start)
        {
            throw new LLMStructuredOutputException("LLM response contains an incomplete JSON value", text);
        }
        return trimmed[start..(end + 1)];
    }
}
