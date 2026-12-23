using System.Collections.Concurrent;
using System.Reflection;

namespace Reactifact;

/// <summary>
/// Registry of compile-time generated <c>[Node]</c> method binders. Methods
/// without a registered binder fall back to the reflection binder.
/// </summary>
public static class NodeMethodRegistry
{
    private static readonly ConcurrentDictionary<MethodInfo, NodeBinderFactory> Factories = new();

    /// <summary>Registers a generated binder factory for the method represented by <paramref name="method"/>.</summary>
    public static void Register(MethodInfo method, NodeBinderFactory factory)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(factory);
        Factories[method] = factory;
    }

    /// <summary>True when a generated binder was registered for the delegate's method.</summary>
    public static bool HasGeneratedBinder(Delegate compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        return Factories.ContainsKey(compute.Method);
    }

    /// <summary>
    /// Resolves an input binding key by name (case-insensitive), returning the
    /// actual key from <paramref name="inputs"/> or null when no binding exists.
    /// </summary>
    public static string? ResolveInputKey(IReadOnlyDictionary<string, Port>? inputs, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (inputs is null || inputs.Count == 0)
        {
            return null;
        }
        if (inputs.ContainsKey(name))
        {
            return name;
        }
        foreach (var key in inputs.Keys)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }
        return null;
    }

    /// <summary>Resolves a required input binding key or throws a clear node configuration error.</summary>
    public static string RequireInputKey(IReadOnlyDictionary<string, Port>? inputs, string name, string nodeName) =>
        ResolveInputKey(inputs, name)
        ?? throw new InvalidOperationException(
            $"node '{nodeName}': no input binding named '{name}' was supplied in Inputs.Of(...)");

    internal static bool TryCreateBinder<TOut>(
        Delegate compute,
        IReadOnlyDictionary<string, Port>? inputs,
        string nodeName,
        out Func<NodeContext<TOut>, Task<NodeOutput<TOut>>>? binder)
    {
        binder = null;
        if (!Factories.TryGetValue(compute.Method, out var factory))
        {
            return false;
        }
        if (factory(compute, inputs, nodeName) is Func<NodeContext<TOut>, Task<NodeOutput<TOut>>> typed)
        {
            binder = typed;
            return true;
        }
        return false;
    }
}
