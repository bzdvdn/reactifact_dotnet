namespace Reactifact;

/// <summary>
/// Asynchronous optional store-side filtered, paginated trace query contract.
/// Built-in durable stores implement this so ASP.NET Core and other async hosts
/// never block a request thread on database I/O.
/// </summary>
public interface IAsyncTraceQueryStore : ITraceQueryStore
{
    /// <summary>Returns traces matching <paramref name="query"/> and the total match count asynchronously.</summary>
    ValueTask<TracePage> QueryAsync(TraceQuery query, CancellationToken cancellationToken = default);
}
