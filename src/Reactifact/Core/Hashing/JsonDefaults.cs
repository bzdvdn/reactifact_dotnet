using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Reactifact;

/// <summary>Shared serializer settings for artifact payloads (camelCase, string enums).</summary>
public static class JsonDefaults
{
    /// <summary>The serializer options used for artifact payloads and content hashing.</summary>
    public static readonly JsonSerializerOptions Options = Create();

    /// <summary>
    /// Prepends a source-generated <see cref="IJsonTypeInfoResolver"/> (for
    /// example a <c>JsonSerializerContext</c>) to the shared options. Call
    /// during startup before the first serialization; trimming- and AOT-friendly
    /// apps should register metadata for every persisted payload type.
    /// </summary>
    public static void AddTypeInfoResolver(IJsonTypeInfoResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        if (Options.IsReadOnly)
        {
            throw new InvalidOperationException(
                "JsonDefaults.Options is already in use; register type info resolvers during startup " +
                "before the first serialization.");
        }
        Options.TypeInfoResolverChain.Insert(0, resolver);
    }

    private static JsonSerializerOptions Create()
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
}
