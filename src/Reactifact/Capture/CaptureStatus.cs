using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Whether a capture pinned enough to be checked later. String-backed like Python <c>StrEnum</c>.</summary>
[JsonConverter(typeof(CaptureStatusJsonConverter))]
public readonly record struct CaptureStatus
{
    private readonly string? _value;

    /// <summary>Creates a status from a non-empty string (custom vocabulary is allowed).</summary>
    public CaptureStatus(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>The capture pinned enough to be checked later.</summary>
    public static CaptureStatus Ok => new("ok");

    /// <summary>The capture hashes canonical content because raw source bytes were unavailable.</summary>
    public static CaptureStatus Partial => new("partial");

    /// <summary>Resolving or capturing the source failed.</summary>
    public static CaptureStatus Failed => new("failed");

    /// <summary>The capture was skipped.</summary>
    public static CaptureStatus Skipped => new("skipped");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(CaptureStatus value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator CaptureStatus(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(CaptureStatus left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(CaptureStatus left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, CaptureStatus right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, CaptureStatus right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(CaptureStatus other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class CaptureStatusJsonConverter : JsonConverter<CaptureStatus>
{
    public override CaptureStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("capture status cannot be null"));

    public override void Write(Utf8JsonWriter writer, CaptureStatus value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
