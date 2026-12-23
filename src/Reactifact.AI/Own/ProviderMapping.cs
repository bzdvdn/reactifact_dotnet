using System.Globalization;
using System.Text.Json;

namespace Reactifact.AI;

internal static class ProviderMapping
{
    public static Dictionary<string, object?> Normalize(IReadOnlyDictionary<string, object?> values)
    {
        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            normalized[pair.Key.ToLowerInvariant()] = pair.Value;
        }
        return normalized;
    }

    public static Dictionary<string, object?> FromEnvironment(
        string prefix,
        Func<string, string?> getEnvironment,
        params string[] names)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var envName = (prefix + name).ToUpperInvariant();
            var value = getEnvironment(envName) ?? getEnvironment(prefix + name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                values[prefix + name] = value;
            }
        }
        return Normalize(values);
    }

    public static object? GetRaw(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name) =>
        normalized.TryGetValue((prefix + name).ToLowerInvariant(), out var value) ? value : null;

    public static string? GetString(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        var text = raw switch
        {
            null => null,
            string value => value,
            JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString(),
            JsonElement element when element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonElement element => element.ToString(),
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture),
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    public static double? GetDouble(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        if (raw is null)
        {
            return null;
        }
        try
        {
            return raw switch
            {
                JsonElement { ValueKind: JsonValueKind.Number } element => element.GetDouble(),
                JsonElement { ValueKind: JsonValueKind.String } element =>
                    double.Parse(element.GetString()!, CultureInfo.InvariantCulture),
                string text => double.Parse(text, CultureInfo.InvariantCulture),
                _ => Convert.ToDouble(raw, CultureInfo.InvariantCulture),
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new ArgumentException($"invalid numeric value for '{name}'", nameof(normalized), ex);
        }
    }

    public static int? GetInt(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        if (raw is null)
        {
            return null;
        }
        try
        {
            return raw switch
            {
                JsonElement { ValueKind: JsonValueKind.Number } element => element.GetInt32(),
                JsonElement { ValueKind: JsonValueKind.String } element =>
                    int.Parse(element.GetString()!, CultureInfo.InvariantCulture),
                string text => int.Parse(text, CultureInfo.InvariantCulture),
                _ => Convert.ToInt32(raw, CultureInfo.InvariantCulture),
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new ArgumentException($"invalid integer value for '{name}'", nameof(normalized), ex);
        }
    }

    public static bool? GetBool(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        if (raw is null)
        {
            return null;
        }
        return raw switch
        {
            bool value => value,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.String } element => ParseBool(element.GetString()),
            string text => ParseBool(text),
            _ => Convert.ToBoolean(raw, CultureInfo.InvariantCulture),
        };
    }

    private static bool? ParseBool(string? text) =>
        bool.TryParse(text, out var value) ? value : null;

    public static IReadOnlyDictionary<string, string> GetStringMap(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        if (raw is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in AsObjectMap(raw, name))
        {
            result[pair.Key] = pair.Value switch
            {
                null => "",
                JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString() ?? "",
                JsonElement element => element.ToString(),
                _ => Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? "",
            };
        }
        return result;
    }

    public static IReadOnlyDictionary<string, object?> GetObjectMap(
        IReadOnlyDictionary<string, object?> normalized,
        string prefix,
        string name)
    {
        var raw = GetRaw(normalized, prefix, name);
        return raw is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : AsObjectMap(raw, name);
    }

    private static Dictionary<string, object?> AsObjectMap(object raw, string name)
    {
        object? value = raw;
        if (value is string text)
        {
            try
            {
                value = JsonSerializer.Deserialize<JsonElement>(text, JsonDefaults.Options);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"invalid JSON object for '{name}'", nameof(raw), ex);
            }
        }
        if (value is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                return AsObjectMap(element.GetString() ?? "{}", name);
            }
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"'{name}' must be a JSON object", nameof(raw));
            }
            var fromJson = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                fromJson[property.Name] = ConvertJson(property.Value);
            }
            return fromJson;
        }
        if (value is IReadOnlyDictionary<string, object?> readOnly)
        {
            return new Dictionary<string, object?>(readOnly, StringComparer.Ordinal);
        }
        if (value is IDictionary<string, object?> dictionary)
        {
            return new Dictionary<string, object?>(dictionary, StringComparer.Ordinal);
        }
        if (value is System.Collections.IDictionary nonGeneric)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (System.Collections.DictionaryEntry entry in nonGeneric)
            {
                if (entry.Key is string key)
                {
                    result[key] = entry.Value;
                }
            }
            return result;
        }
        throw new ArgumentException($"'{name}' must be an object/dictionary/JSON object", nameof(raw));
    }

    private static object? ConvertJson(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble(),
        JsonValueKind.Array => element.EnumerateArray().Select(ConvertJson).ToArray(),
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(
            property => property.Name,
            property => ConvertJson(property.Value),
            StringComparer.Ordinal),
        _ => element.GetRawText(),
    };

}
