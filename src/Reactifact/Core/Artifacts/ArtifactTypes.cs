using System.Collections.Concurrent;
using System.Reflection;

namespace Reactifact;

/// <summary>
/// Maps CLR artifact types to stable type ids. Resolving a type id only looks
/// at explicitly registered types; call <see cref="Register(Type)"/> for types
/// that may arrive from persisted state.
/// </summary>
public static class ArtifactTypes
{
    private static readonly ConcurrentDictionary<Type, string> Cache = new();
    private static readonly ConcurrentDictionary<string, Type> ById = new(StringComparer.Ordinal);

    static ArtifactTypes()
    {
        Register(typeof(PendingQuestion));
        Register(typeof(PendingAction));
        Register(typeof(Deletion));
        Register(typeof(SourceCapture));
        Register(typeof(ReplayRecord));
    }

    /// <summary>
    /// Returns (and registers) the stable type id of an artifact type. The
    /// default id is the full CLR type name with nested types separated by dots.
    /// </summary>
    public static string IdOf(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var id = Cache.GetOrAdd(type, static t =>
        {
            var attribute = t.GetCustomAttribute<ArtifactTypeAttribute>();
            return attribute?.Id ?? (t.FullName ?? t.Name).Replace('+', '.');
        });
        if (ById.TryAdd(id, type))
        {
            return id;
        }
        if (!ById.TryGetValue(id, out var existing) || existing != type)
        {
            throw new InvalidOperationException(
                $"artifact type id '{id}' is already registered for '{existing?.FullName ?? "unknown"}'; " +
                $"cannot register '{type.FullName}' with the same id");
        }
        return id;
    }

    /// <summary>Returns the stable type id of <typeparamref name="T"/>.</summary>
    public static string IdOf<T>() => IdOf(typeof(T));

    /// <summary>
    /// Registers a type explicitly so that <see cref="TryResolve"/> can map its
    /// type id back to a CLR type (needed after loading persisted state).
    /// </summary>
    public static void Register(Type type) => _ = IdOf(type);

    /// <summary>Registers <typeparamref name="T"/> explicitly.</summary>
    public static void Register<T>() => Register(typeof(T));

    /// <summary>Resolves a registered type id to its CLR type.</summary>
    public static bool TryResolve(string id, out Type? type)
    {
        if (ById.TryGetValue(id, out var found))
        {
            type = found;
            return true;
        }
        type = null;
        return false;
    }

    /// <summary>Lower-case prefix used for auto-generated artifact ids.</summary>
    public static string PrefixOf(Type type)
    {
        var id = IdOf(type);
        var dot = id.LastIndexOf('.');
        return (dot >= 0 ? id[(dot + 1)..] : id).ToLowerInvariant();
    }
}
