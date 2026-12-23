namespace Reactifact;

/// <summary>Storage for one serialized <see cref="Context"/> checkpoint blob (workspace-style).</summary>
public interface ICheckpointStore
{
    /// <summary>Saves a context snapshot, replacing the previous checkpoint.</summary>
    void Save(Context context);

    /// <summary>Loads the saved context snapshot, or null when absent.</summary>
    Context? Load();

    /// <summary>Deletes the saved checkpoint; returns true when it existed.</summary>
    bool Delete();
}
