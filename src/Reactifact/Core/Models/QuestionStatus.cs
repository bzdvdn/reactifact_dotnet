using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Lifecycle status of a pending question. String-backed like Python <c>StrEnum</c>; custom raw strings remain accepted.</summary>
[JsonConverter(typeof(QuestionStatusJsonConverter))]
public readonly record struct QuestionStatus
{
    private readonly string? _value;

    /// <summary>Creates a value from a non-empty string (custom vocabulary is allowed).</summary>
    public QuestionStatus(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>Waiting for a human answer.</summary>
    public static QuestionStatus Pending => new("pending");
    /// <summary>An answer was supplied via Context.ResolveQuestion.</summary>
    public static QuestionStatus Resolved => new("resolved");
    /// <summary>The answer was bridged into a typed artifact.</summary>
    public static QuestionStatus Answered => new("answered");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(QuestionStatus value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator QuestionStatus(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(QuestionStatus left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(QuestionStatus left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, QuestionStatus right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, QuestionStatus right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(QuestionStatus other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class QuestionStatusJsonConverter : JsonConverter<QuestionStatus>
{
    public override QuestionStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("question status cannot be null"));

    public override void Write(Utf8JsonWriter writer, QuestionStatus value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
