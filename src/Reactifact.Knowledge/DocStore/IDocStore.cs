namespace Reactifact.Knowledge;

/// <summary>Incremental-ingestion state: per-source fingerprints plus a run history.</summary>
public interface IDocStore
{
    /// <summary>Path backing this store.</summary>
    string Path { get; }

    /// <summary>Returns the stored fingerprint for a URI, or null.</summary>
    DocEntry? Entry(string sourceId, string signature, string uri);

    /// <summary>Replaces one source's state; returns how many documents disappeared.</summary>
    int Commit(string sourceId, string signature, IReadOnlyDictionary<string, DocEntry> current);

    /// <summary>Flushes pending state (no-op for transactional backends).</summary>
    void Save();

    /// <summary>Appends a run record and prunes per-source history.</summary>
    void RecordRun(string sourceId, RunRecord record);

    /// <summary>Recent runs for one source, newest first.</summary>
    IReadOnlyList<RunRecord> Runs(string sourceId);

    /// <summary>Most recent run for one source, or null.</summary>
    RunRecord? LastRun(string sourceId);

    /// <summary>Stored sources and their document counts, sorted by source id.</summary>
    IReadOnlyList<(string SourceId, int Documents)> Sources();

    /// <summary>Per-source status and recent runs for a JSON endpoint.</summary>
    IReadOnlyList<Dictionary<string, object?>> Snapshot(int history = 10);
}
