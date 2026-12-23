namespace Reactifact;

/// <summary>
/// Typed key for registering multiple resources of the same CLR type on
/// <see cref="RuntimeResources"/> (for example a primary and a replica store).
/// Keys are equal by name and resource type.
/// </summary>
/// <typeparam name="T">Resource type addressed by the key.</typeparam>
public sealed class ResourceKey<T>(string name) : IEquatable<ResourceKey<T>> where T : class
{
    /// <summary>Key name, for example <c>primary</c>.</summary>
    public string Name { get; } = !string.IsNullOrWhiteSpace(name)
        ? name
        : throw new ArgumentException("resource key name must be non-empty", nameof(name));

    /// <inheritdoc />
    public bool Equals(ResourceKey<T>? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ResourceKey<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(typeof(T), Name);

    /// <inheritdoc />
    public override string ToString() => $"ResourceKey<{typeof(T).Name}>({Name})";
}
