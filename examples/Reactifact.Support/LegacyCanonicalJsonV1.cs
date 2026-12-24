using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Reactifact.Support;

/// <summary>
/// Frozen verifier for pre-tag approval hashes. Do not edit this class: if the
/// canonical form ever needs to change, add a new versioned verifier and keep
/// this implementation and its test vector unchanged forever.
/// </summary>
public static class LegacyCanonicalJsonV1
{
    /// <summary>Canonicalization tag used before approval hash tags were introduced.</summary>
    public const string CanonicalizationVersion = "reactifact-canonical-v1";

    private static readonly JsonSerializerOptions SerializerOptions = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>Serializes a value with the frozen pre-tag canonical JSON profile.</summary>
    public static string CanonicalJsonV1(object? value)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            WriteNode(ToNode(value), writer);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>SHA-256 hex digest of <see cref="CanonicalJsonV1"/>.</summary>
    public static string DataHash(object? value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJsonV1(value))));

    private static JsonNode? ToNode(object? value)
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
        return JsonSerializer.SerializeToNode(value, value.GetType(), SerializerOptions);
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
                foreach (var pair in obj.OrderBy(pair => pair.Key, StringComparer.Ordinal))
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
        writer.WriteRawValue(value.ToJsonString(SerializerOptions));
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
