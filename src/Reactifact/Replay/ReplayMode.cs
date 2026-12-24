using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>Replay verdict for a join retry. String-backed like Python <c>Literal</c>.</summary>
[JsonConverter(typeof(ReplayModeJsonConverter))]
public readonly record struct ReplayMode
{
    private readonly string? _value;

    /// <summary>Creates a replay mode from a non-empty string.</summary>
    public ReplayMode(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The wire string value.</summary>
    public string Value => _value ?? "";

    /// <summary>The retry started from the exact recorded state.</summary>
    public static ReplayMode Replay => new("replay");

    /// <summary>Drift was explicitly accepted and the retry is a fresh run.</summary>
    public static ReplayMode FreshAfterDrift => new("fresh_after_drift");

    /// <summary>The state did not match the recorded join error.</summary>
    public static ReplayMode Drift => new("drift");

    /// <summary>Implicitly exposes the value as its wire string.</summary>
    public static implicit operator string(ReplayMode value) => value.Value;

    /// <summary>Implicitly accepts raw strings.</summary>
    public static implicit operator ReplayMode(string value) => new(value);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator ==(ReplayMode left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a value with a raw string.</summary>
    public static bool operator !=(ReplayMode left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator ==(string? left, ReplayMode right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a value.</summary>
    public static bool operator !=(string? left, ReplayMode right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(ReplayMode other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class ReplayModeJsonConverter : JsonConverter<ReplayMode>
{
    public override ReplayMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("replay mode cannot be null"));

    public override void Write(Utf8JsonWriter writer, ReplayMode value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
