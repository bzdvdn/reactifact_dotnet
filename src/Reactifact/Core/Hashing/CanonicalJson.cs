using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Reactifact;

/// <summary>
/// Deterministic JSON profiles: object keys sorted ordinally, no insignificant
/// whitespace, UTF-8, numbers normalized to their numeric value (so <c>1</c>
/// and <c>1.0</c> hash identically). The default profile is named
/// <c>reactifact-canonical-v1</c> and named canonicalizers can be registered
/// so old receipts stay re-verifiable under their original tag.
/// </summary>
public static class CanonicalJson
{
    /// <summary>Tag of the default .NET canonicalization profile.</summary>
    public const string DefaultVersion = "reactifact-canonical-v1";

    private static readonly ConcurrentDictionary<string, Func<object?, string>> Canonicalizers =
        new(StringComparer.Ordinal)
        {
            [DefaultVersion] = CanonicalV1,
        };

    /// <summary>
    /// Registers a named canonicalizer so old receipts can be re-derived using
    /// the exact canonicalization tag they recorded.
    /// </summary>
    public static void RegisterCanonicalizer(string version, Func<object?, string> canonicalizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(canonicalizer);
        Canonicalizers[version.Trim()] = canonicalizer;
    }

    /// <summary>Returns true when a canonicalizer is registered under <paramref name="version"/>.</summary>
    public static bool IsCanonicalizationRegistered(string version) =>
        Canonicalizers.ContainsKey(version?.Trim() ?? "");

    /// <summary>Serializes a value using the default canonicalization profile.</summary>
    public static string Serialize(object? value) => Serialize(value, DefaultVersion);

    /// <summary>Serializes a value using the named canonicalization profile.</summary>
    /// <exception cref="ArgumentException">The canonicalization tag is unknown.</exception>
    public static string Serialize(object? value, string canonicalization)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalization);
        var tag = canonicalization.Trim();
        if (!Canonicalizers.TryGetValue(tag, out var canonicalizer))
        {
            throw new ArgumentException(
                $"unknown canonicalization version '{canonicalization}'",
                nameof(canonicalization));
        }
        return canonicalizer(value);
    }

    private static string CanonicalV1(object? value) => Serialize(ToNode(value));

    /// <summary>Converts a value to a JSON node tree using <see cref="JsonDefaults.Options"/>.</summary>
    public static JsonNode? ToNode(object? value)
    {
        if (value is null)
        {
            return null;
        }
        if (value is JsonNode node)
        {
            return node;
        }
        if (value is JsonElement element)
        {
            return JsonNode.Parse(element.GetRawText());
        }
        return JsonSerializer.SerializeToNode(value, value.GetType(), JsonDefaults.Options);
    }

    /// <summary>Serializes a JSON node tree in canonical form.</summary>
    public static string Serialize(JsonNode? node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            WriteNode(node, writer);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteNode(JsonNode? node, Utf8JsonWriter writer)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(pair.Key);
                    WriteNode(pair.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteNode(item, writer);
                }
                writer.WriteEndArray();
                break;
            case JsonValue value:
                WriteValue(value, writer);
                break;
        }
    }

    private static void WriteValue(JsonValue value, Utf8JsonWriter writer)
    {
        if (value.TryGetValue<JsonElement>(out var element))
        {
            WriteElement(element, writer);
            return;
        }
        if (value.TryGetValue<string>(out var text))
        {
            writer.WriteStringValue(text);
            return;
        }
        if (value.TryGetValue<bool>(out var flag))
        {
            writer.WriteBooleanValue(flag);
            return;
        }
        if (value.TryGetValue<int>(out var integer))
        {
            writer.WriteNumberValue(integer);
            return;
        }
        if (value.TryGetValue<long>(out var longInteger))
        {
            writer.WriteNumberValue(longInteger);
            return;
        }
        if (value.TryGetValue<double>(out var real))
        {
            writer.WriteNumberValue(Normalize(real));
            return;
        }
        if (value.TryGetValue<decimal>(out var exact))
        {
            writer.WriteRawValue(NormalizeDecimal(exact));
            return;
        }
        writer.WriteRawValue(value.ToJsonString(JsonDefaults.Options));
    }

    private static void WriteElement(JsonElement element, Utf8JsonWriter writer)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            element.WriteTo(writer);
            return;
        }
        if (element.TryGetInt64(out var integer))
        {
            writer.WriteNumberValue(integer);
            return;
        }
        if (element.TryGetUInt64(out var unsigned))
        {
            writer.WriteNumberValue(unsigned);
            return;
        }
        writer.WriteNumberValue(Normalize(element.GetDouble()));
    }

    private static double Normalize(double value) => value == 0 ? 0 : value;

    private static string NormalizeDecimal(decimal value) =>
        value.ToString("0.#############################", System.Globalization.CultureInfo.InvariantCulture);
}
