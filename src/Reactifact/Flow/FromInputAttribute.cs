namespace Reactifact;

/// <summary>Forces a node method parameter to bind the named Flow input port.</summary>
[AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
public sealed class FromInputAttribute(string name) : Attribute
{
    /// <summary>Input binding name in the node's <c>Inputs.Of(...)</c> dictionary.</summary>
    public string Name { get; } = !string.IsNullOrWhiteSpace(name)
        ? name
        : throw new ArgumentException("input binding name must be non-empty", nameof(name));
}
