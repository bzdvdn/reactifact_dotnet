using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reactifact;

/// <summary>
/// Typed provenance relation name (a string-backed value like Python
/// <c>RelationName</c>). Well-known values are available as static properties;
/// custom raw strings remain accepted through implicit conversions.
/// </summary>
[JsonConverter(typeof(RelationNameJsonConverter))]
public readonly record struct RelationName
{
    private readonly string? _value;

    /// <summary>Creates a relation name from a non-empty string.</summary>
    public RelationName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    /// <summary>The string value written to relations and snapshots.</summary>
    public string Value => _value ?? "";

    /// <summary>The artifact is supported by the target.</summary>
    public static RelationName SupportedBy => new(Relations.SupportedBy);

    /// <summary>The artifact was derived from the target.</summary>
    public static RelationName DerivedFrom => new(Relations.DerivedFrom);

    /// <summary>The artifact was extracted from the target.</summary>
    public static RelationName ExtractedFrom => new(Relations.ExtractedFrom);

    /// <summary>The artifact was materialized from the target.</summary>
    public static RelationName MaterializedFrom => new(Relations.MaterializedFrom);

    /// <summary>The artifact was resolved from the target.</summary>
    public static RelationName ResolvedFrom => new(Relations.ResolvedFrom);

    /// <summary>The artifact was calculated from the target.</summary>
    public static RelationName CalculatedFrom => new(Relations.CalculatedFrom);

    /// <summary>The artifact is refuted by the target.</summary>
    public static RelationName RefutedBy => new(Relations.RefutedBy);

    /// <summary>The artifact is contradicted by the target.</summary>
    public static RelationName ContradictedBy => new(Relations.ContradictedBy);

    /// <summary>All well-known relation names in Python order.</summary>
    public static IReadOnlyList<RelationName> All { get; } =
    [
        SupportedBy, DerivedFrom, ExtractedFrom, MaterializedFrom,
        ResolvedFrom, CalculatedFrom, RefutedBy, ContradictedBy,
    ];

    /// <summary>Parses a raw relation string (custom names are allowed).</summary>
    public static RelationName Parse(string value) => new(value);

    /// <summary>Attempts to parse a non-empty relation string.</summary>
    public static bool TryParse(string? value, out RelationName relation)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            relation = default;
            return false;
        }
        relation = new RelationName(value);
        return true;
    }

    /// <summary>Implicitly exposes the relation as its wire string.</summary>
    public static implicit operator string(RelationName relation) => relation.Value;

    /// <summary>Implicitly accepts raw strings wherever a relation name is expected.</summary>
    public static implicit operator RelationName(string value) => new(value);

    /// <summary>Compares a relation name with a raw string.</summary>
    public static bool operator ==(RelationName left, string? right) =>
        string.Equals(left.Value, right, StringComparison.Ordinal);

    /// <summary>Compares a relation name with a raw string.</summary>
    public static bool operator !=(RelationName left, string? right) => !(left == right);

    /// <summary>Compares a raw string with a relation name.</summary>
    public static bool operator ==(string? left, RelationName right) =>
        string.Equals(left, right.Value, StringComparison.Ordinal);

    /// <summary>Compares a raw string with a relation name.</summary>
    public static bool operator !=(string? left, RelationName right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(RelationName other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;
}

internal sealed class RelationNameJsonConverter : JsonConverter<RelationName>
{
    public override RelationName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        RelationName.Parse(reader.GetString() ?? throw new JsonException("relation name cannot be null"));

    public override void Write(Utf8JsonWriter writer, RelationName value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
