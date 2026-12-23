namespace Reactifact;

/// <summary>
/// Correlation scope for node inputs (Python <c>Scope</c> equivalent): reads a
/// field (with aliases), a custom key selector or an owner type from the
/// trigger artifact and filters inputs that match the same scope value.
/// A plain string implicitly creates a field scope.
/// </summary>
public sealed class Scope
{
    private Scope(string? field, IReadOnlyList<string> aliases, Func<object, object?>? key, Type? owner)
    {
        Field = field ?? "";
        Aliases = aliases;
        Key = key;
        Owner = owner;
    }

    /// <summary>Primary payload field or property name; empty for key scopes.</summary>
    public string Field { get; }

    /// <summary>Alias field names tried when the primary field is missing or null.</summary>
    public IReadOnlyList<string> Aliases { get; }

    /// <summary>Optional custom key selector over trigger/candidate payloads.</summary>
    public Func<object, object?>? Key { get; }

    /// <summary>
    /// Optional owner type: if the trigger is an owner instance its artifact id
    /// becomes the scope value; owner artifacts match by id, other artifacts by field.
    /// </summary>
    public Type? Owner { get; }

    /// <summary>Creates a field scope with optional alias field names.</summary>
    public static Scope ByField(string field, params string[] aliases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(aliases);
        return new Scope(field, aliases.Where(alias => !string.IsNullOrWhiteSpace(alias)).ToArray(), null, null);
    }

    /// <summary>Creates a scope with a custom key selector applied to payloads.</summary>
    public static Scope ByKey(Func<object, object?> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new Scope(null, [], key, null);
    }

    /// <summary>Returns a copy of this scope with an owner type.</summary>
    public Scope WithOwner(Type owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return new Scope(Field.Length == 0 ? null : Field, Aliases, Key, owner);
    }

    /// <summary>Returns a copy of this scope with a generic owner type (owner id becomes the scope key).</summary>
    public Scope WithOwner<TOwner>() => WithOwner(typeof(TOwner));

    /// <summary>Implicitly creates a field scope from a raw field name.</summary>
    public static implicit operator Scope(string field) => ByField(field);

    /// <inheritdoc />
    public override string ToString() => Field.Length > 0 ? Field : "key";
}
