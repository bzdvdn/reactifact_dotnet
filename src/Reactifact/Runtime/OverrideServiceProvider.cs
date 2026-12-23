namespace Reactifact;

/// <summary>Service provider wrapper that answers one service type with a fixed instance.</summary>
internal sealed class OverrideServiceProvider(IServiceProvider? inner, Type serviceType, object instance)
    : IServiceProvider
{
    public object? GetService(Type requestedType) =>
        requestedType == serviceType ? instance : inner?.GetService(requestedType);
}
