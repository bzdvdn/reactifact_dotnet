namespace Reactifact;

/// <summary>Thrown when a node asks for a service that is not registered in the runtime services.</summary>
/// <param name="serviceType">The requested service type.</param>
public sealed class MissingResourceException(Type serviceType)
    : Exception($"required service '{serviceType.Name}' is not registered")
{
    /// <summary>The requested service type.</summary>
    public Type ServiceType { get; } = serviceType;
}
