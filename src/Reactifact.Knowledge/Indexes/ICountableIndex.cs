namespace Reactifact.Knowledge;

/// <summary>Optional point-count capability for status pages and health checks.</summary>
public interface ICountableIndex
{
    /// <summary>Number of stored points.</summary>
    ValueTask<int> CountAsync(CancellationToken cancellationToken = default);
}
