using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Lifecycle status of an outbox action. String-backed like Python <c>StrEnum</c>; custom raw strings remain accepted.</summary>
[JsonConverter(typeof(ActionStatusJsonConverter))]
public readonly record struct ActionStatus
{
    private readonly string? _value;

    /// <summary>Creates a value from a non-empty string (custom vocabulary is allowed).</summary>
    public ActionStatus(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>Waiting for the outbox dispatcher.</summary>
    public static ActionStatus Pending => new("pending");
    /// <summary>Dispatched successfully.</summary>
    public static ActionStatus Dispatched => new("dispatched");
    /// <summary>The last dispatch attempt failed.</summary>
    public static ActionStatus Failed => new("failed");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(ActionStatus value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator ActionStatus(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(ActionStatus left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(ActionStatus left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, ActionStatus right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, ActionStatus right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(ActionStatus other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class ActionStatusJsonConverter : JsonConverter<ActionStatus>
{
    public override ActionStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("action status cannot be null"));

    public override void Write(Utf8JsonWriter writer, ActionStatus value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
