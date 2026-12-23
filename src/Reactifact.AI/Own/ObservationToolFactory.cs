using System.Globalization;
using System.Text.Json;

namespace Reactifact.AI;

/// <summary>Builds framework tools for reading stored observations.</summary>
public static class ObservationToolFactory
{
    /// <summary>Creates a paged <c>read_observation</c> tool over an <see cref="IObservationStore"/>.</summary>
    /// <param name="store">Observation store to read from.</param>
    /// <param name="name">Tool name (default <c>read_observation</c>).</param>
    /// <param name="maxChars">Maximum characters returned per page (default 4000).</param>
    /// <param name="description">Optional tool description.</param>
    public static LLMTool CreateReadTool(
        IObservationStore store,
        string name = "read_observation",
        int maxChars = 4000,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (maxChars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars), "maxChars must be at least 1");
        }
        var schema =
            "{\"type\":\"object\",\"properties\":{\"observation_id\":{\"type\":\"string\"}," +
            "\"offset\":{\"type\":\"integer\",\"default\":0},\"limit\":{\"type\":\"integer\"}}," +
            "\"required\":[\"observation_id\"]}";
        return new LLMTool
        {
            Name = name,
            Description = description ?? "Read a stored tool observation by id, with offset/limit pagination.",
            ParametersSchema = schema,
            Handler = async (argumentsJson, _, cancellationToken) =>
            {
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("observation_id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(idElement.GetString()))
                {
                    return "NOT_FOUND: observation_id is required";
                }
                var id = idElement.GetString()!;
                var observation = await store.GetAsync(id, cancellationToken).ConfigureAwait(false);
                if (observation is null)
                {
                    return $"NOT_FOUND: unknown observation: '{id}'";
                }
                var content = !string.IsNullOrEmpty(observation.Output)
                    ? observation.Output
                    : !string.IsNullOrEmpty(observation.ModelOutput)
                        ? observation.ModelOutput
                        : observation.Error;
                var offset = ReadInt(root, "offset", 0);
                var limit = Math.Clamp(ReadInt(root, "limit", maxChars), 1, maxChars);
                var start = Math.Clamp(offset, 0, content.Length);
                var chunk = start >= content.Length
                    ? ""
                    : content.Substring(start, Math.Min(limit, content.Length - start));
                var next = start + chunk.Length < content.Length ? start + chunk.Length : (int?)null;
                return JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["text"] = chunk,
                    ["observation_id"] = id,
                    ["tool"] = observation.Tool,
                    ["offset"] = start,
                    ["limit"] = limit,
                    ["total_chars"] = content.Length,
                    ["next_offset"] = next,
                    ["error"] = observation.Error,
                }, JsonDefaults.Options);
            },
        };
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (root.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out var value))
        {
            return value;
        }
        return fallback;
    }
}
