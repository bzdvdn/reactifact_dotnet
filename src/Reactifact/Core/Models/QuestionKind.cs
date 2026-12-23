using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Known question kinds emitted or recognised by the framework. String-backed like Python <c>StrEnum</c>; custom raw strings remain accepted.</summary>
[JsonConverter(typeof(QuestionKindJsonConverter))]
public readonly record struct QuestionKind
{
    private readonly string? _value;

    /// <summary>Creates a value from a non-empty string (custom vocabulary is allowed).</summary>
    public QuestionKind(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>General question.</summary>
    public static QuestionKind General => new("general");
    /// <summary>Approval request.</summary>
    public static QuestionKind Approval => new("approval");
    /// <summary>Legacy approval spelling.</summary>
    public static QuestionKind Approve => new("approve");
    /// <summary>Clarification request.</summary>
    public static QuestionKind Clarify => new("clarify");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(QuestionKind value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator QuestionKind(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(QuestionKind left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(QuestionKind left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, QuestionKind right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, QuestionKind right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(QuestionKind other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class QuestionKindJsonConverter : JsonConverter<QuestionKind>
{
    public override QuestionKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("question kind cannot be null"));

    public override void Write(Utf8JsonWriter writer, QuestionKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
