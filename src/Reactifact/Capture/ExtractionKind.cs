using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>How an extraction can be verified. String-backed like Python <c>StrEnum</c>.</summary>
[JsonConverter(typeof(ExtractionKindJsonConverter))]
public readonly record struct ExtractionKind
{
    private readonly string? _value;

    /// <summary>Creates an extraction kind from a non-empty string (custom vocabulary is allowed).</summary>
    public ExtractionKind(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>Deterministic code can be re-run and compared.</summary>
    public static ExtractionKind Deterministic => new("deterministic");

    /// <summary>A model produced the extraction.</summary>
    public static ExtractionKind Model => new("model");

    /// <summary>An external attestor produced or verified the extraction.</summary>
    public static ExtractionKind Attested => new("attested");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(ExtractionKind value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator ExtractionKind(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(ExtractionKind left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(ExtractionKind left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, ExtractionKind right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, ExtractionKind right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(ExtractionKind other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class ExtractionKindJsonConverter : JsonConverter<ExtractionKind>
{
    public override ExtractionKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("extraction kind cannot be null"));

    public override void Write(Utf8JsonWriter writer, ExtractionKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
