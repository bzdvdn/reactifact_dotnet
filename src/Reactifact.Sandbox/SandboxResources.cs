namespace Reactifact.Sandbox;

/// <summary>Convenience helpers for registering sandbox backends on runtime resources.</summary>
public static class SandboxResources
{
    /// <summary>Creates resources with <paramref name="backend"/> registered as <see cref="ISandboxBackend"/>.</summary>
    public static RuntimeResources Create(ISandboxBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var resources = new RuntimeResources();
        resources.Register<ISandboxBackend>(backend);
        return resources;
    }
}
