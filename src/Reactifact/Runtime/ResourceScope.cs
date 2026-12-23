namespace Reactifact;

/// <summary>Scope that owns a <see cref="RuntimeResources"/> instance and disposes it on exit.</summary>
public sealed class ResourceScope : IAsyncDisposable, IDisposable
{
    private ResourceScope(RuntimeResources resources) => Resources = resources;

    /// <summary>Resources built for this scope.</summary>
    public RuntimeResources Resources { get; }

    /// <summary>Builds resources with a synchronous factory.</summary>
    public static ResourceScope Create(Func<RuntimeResources> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new ResourceScope(factory() ?? throw new InvalidOperationException("resources factory returned null"));
    }

    /// <summary>Builds resources with an asynchronous factory.</summary>
    public static async Task<ResourceScope> CreateAsync(Func<Task<RuntimeResources>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var resources = await factory().ConfigureAwait(false)
                        ?? throw new InvalidOperationException("resources factory returned null");
        return new ResourceScope(resources);
    }

    /// <summary>Disposes the scoped resources.</summary>
    public ValueTask DisposeAsync() => Resources.DisposeAsync();

    /// <summary>Disposes the scoped resources synchronously.</summary>
    public void Dispose() => Resources.Dispose();
}
