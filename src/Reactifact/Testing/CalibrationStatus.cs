using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Calibration run completion status. String-backed like Python <c>StrEnum</c>.</summary>
[JsonConverter(typeof(CalibrationStatusJsonConverter))]
public readonly record struct CalibrationStatus
{
    private readonly string? _value;

    /// <summary>Creates a status from a non-empty string.</summary>
    public CalibrationStatus(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>Every fixture/seed run completed without errors.</summary>
    public static CalibrationStatus Ok => new("ok");

    /// <summary>Some fixture/seed runs failed, others succeeded.</summary>
    public static CalibrationStatus Partial => new("partial");

    /// <summary>Every run failed or there were no runs.</summary>
    public static CalibrationStatus Failed => new("failed");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(CalibrationStatus value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator CalibrationStatus(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(CalibrationStatus left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(CalibrationStatus left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, CalibrationStatus right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, CalibrationStatus right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(CalibrationStatus other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class CalibrationStatusJsonConverter : JsonConverter<CalibrationStatus>
{
    public override CalibrationStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("calibration status cannot be null"));

    public override void Write(Utf8JsonWriter writer, CalibrationStatus value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
