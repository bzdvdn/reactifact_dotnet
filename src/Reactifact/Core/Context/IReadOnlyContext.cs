namespace Reactifact;

/// <summary>
/// Read-only view of a <see cref="Context"/>. Flow nodes receive this view so
/// they cannot mutate the snapshot of the current generation: all writes must
/// go through <c>NodeOutput</c> or <c>NodeContext.Effects</c>.
/// </summary>
public interface IReadOnlyContext
{
    /// <summary>Number of committed state transitions.</summary>
    int Version { get; }

    /// <summary>Id of the latest commit, or null when nothing was committed.</summary>
    string? HeadId { get; }

    /// <summary>Pending events in FIFO emission order.</summary>
    IReadOnlyList<ArtifactEvent> PendingEvents { get; }

    /// <summary>Returns all active artifacts in insertion order.</summary>
    IReadOnlyList<IArtifact> ListAll();

    /// <summary>Returns the active artifact with the given id, or null.</summary>
    IArtifact? Get(string id);

    /// <summary>Returns the typed active artifact with the given id, or null.</summary>
    Artifact<T>? Get<T>(string id);

    /// <summary>Returns the typed active artifact with the given id, or throws.</summary>
    Artifact<T> Require<T>(string id);

    /// <summary>Returns active artifacts of a type, optionally including subclasses.</summary>
    IReadOnlyList<IArtifact> List(Type type, bool includeSubclasses = false);

    /// <summary>Returns active artifacts of <typeparamref name="T"/> in insertion order.</summary>
    IReadOnlyList<Artifact<T>> List<T>(bool includeSubclasses = false);

    /// <summary>Returns the latest active artifact of <typeparamref name="T"/>, or null.</summary>
    Artifact<T>? Latest<T>(bool includeSubclasses = false);

    /// <summary>Returns unanswered human questions in creation order.</summary>
    IReadOnlyList<Artifact<PendingQuestion>> PendingQuestions();

    /// <summary>True when at least one human question is still pending.</summary>
    bool HasPendingQuestion();

    /// <summary>Returns the latest pending human question, or null.</summary>
    Artifact<PendingQuestion>? LatestPendingQuestion();

    /// <summary>Returns committed outbox actions still waiting for dispatch.</summary>
    IReadOnlyList<Artifact<PendingAction>> PendingActions();

    /// <summary>Returns the last snapshot of a deleted artifact, or null.</summary>
    IArtifact? LastDeleted(string id);

    /// <summary>Returns provenance edges, optionally filtered by any endpoint.</summary>
    IReadOnlyList<Relation> Relations(string? sourceId = null, string? relation = null, string? targetId = null);

    /// <summary>Returns provenance edges pointing at a target artifact.</summary>
    IReadOnlyList<Relation> Incoming(string targetId, string? relation = null);

    /// <summary>Returns artifacts targeted by outgoing edges of a source artifact.</summary>
    IReadOnlyList<IArtifact> Related(string sourceId, string? relation = null);

    /// <summary>Returns artifacts that have edges pointing at a target artifact.</summary>
    IReadOnlyList<IArtifact> IncomingArtifacts(string targetId, string? relation = null);

    /// <summary>Walks provenance edges behind an artifact breadth-first.</summary>
    IReadOnlyList<ProvenanceStep> Why(IArtifact artifact, IEnumerable<string>? relations = null, int? maxDepth = null);

    /// <summary>Walks provenance edges behind an artifact id breadth-first.</summary>
    IReadOnlyList<ProvenanceStep> Why(string artifactId, IEnumerable<string>? relations = null, int? maxDepth = null);

    /// <summary>Collects source locators reachable through provenance from an artifact.</summary>
    IReadOnlyList<string> Sources(IArtifact artifact, IEnumerable<string>? relations = null, int? maxDepth = null);

    /// <summary>Returns provenance edges whose source or target artifact is absent.</summary>
    IReadOnlyList<Relation> DanglingRelations();

    /// <summary>The commit log in order.</summary>
    IReadOnlyList<Commit> Commits { get; }

    /// <summary>Alias for <see cref="Commits"/>.</summary>
    IReadOnlyList<Commit> History();

    /// <summary>Returns all known versions of an artifact in ascending order.</summary>
    IReadOnlyList<ArtifactVersion> VersionHistory(string artifactId);

    /// <summary>Returns one specific artifact version, or null when unknown.</summary>
    ArtifactVersion? ArtifactVersion(string artifactId, int version);
}
