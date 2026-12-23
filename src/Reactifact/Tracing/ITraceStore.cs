namespace Reactifact;

/// <summary>Storage for run traces. Implementations may persist them across processes.</summary>
public interface ITraceStore
{
    /// <summary>Stores a finished run trace.</summary>
    void Save(RunTrace trace);

    /// <summary>Returns the most recently saved trace, or null when the store is empty.</summary>
    RunTrace? Latest();

    /// <summary>Returns a trace by id, or null when unknown.</summary>
    RunTrace? Get(string id);

    /// <summary>Returns all saved traces in save order.</summary>
    IReadOnlyList<RunTrace> List();

    /// <summary>Removes all saved traces.</summary>
    void Clear();
}
