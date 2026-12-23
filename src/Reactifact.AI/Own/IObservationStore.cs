namespace Reactifact.AI;

/// <summary>Storage boundary for full <see cref="ToolObservation"/> records.</summary>
public interface IObservationStore
{
    /// <summary>Stores an observation and returns its storage id.</summary>
    ValueTask<string> PutAsync(ToolObservation observation, CancellationToken cancellationToken = default);

    /// <summary>Reads an observation by id, or null when absent.</summary>
    ValueTask<ToolObservation?> GetAsync(string observationId, CancellationToken cancellationToken = default);
}
