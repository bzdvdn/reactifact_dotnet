namespace Reactifact;

/// <summary>Thrown when a node or runtime asks for a service or resource that is not registered.</summary>
public sealed class MissingResourceException : Exception
{
    /// <summary>Creates an exception for a missing service type.</summary>
    /// <param name="serviceType">The requested service type.</param>
    public MissingResourceException(Type serviceType)
        : base($"required service '{serviceType.Name}' is not registered")
    {
        ServiceType = serviceType;
    }

    /// <summary>Creates an exception for a missing named or keyed resource.</summary>
    /// <param name="resourceName">Human-readable resource key.</param>
    public MissingResourceException(string resourceName)
        : base($"required resource '{resourceName}' is not registered")
    {
    }

    /// <summary>The requested service type, when the lookup was by CLR type.</summary>
    public Type? ServiceType { get; }
}
