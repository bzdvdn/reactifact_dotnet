namespace Reactifact;

/// <summary>
/// Defensive read-only view handed to flow nodes. It delegates reads to the
/// underlying context without exposing the mutable <see cref="Context"/>
/// instance, so a node cannot cast its way back to mutation APIs.
/// </summary>
internal sealed class ReadOnlyContextView(Context context) : IReadOnlyContext
{
    public int Version => context.Version;

    public string? HeadId => context.HeadId;

    public IReadOnlyList<ArtifactEvent> PendingEvents => context.PendingEvents;

    public IReadOnlyList<IArtifact> ListAll() => context.ListAll();

    public IArtifact? Get(string id) => context.Get(id);

    public Artifact<T>? Get<T>(string id) => context.Get<T>(id);

    public Artifact<T> Require<T>(string id) => context.Require<T>(id);

    public IReadOnlyList<IArtifact> List(Type type, bool includeSubclasses = false) =>
        context.List(type, includeSubclasses);

    public IReadOnlyList<Artifact<T>> List<T>(bool includeSubclasses = false) =>
        context.List<T>(includeSubclasses);

    public Artifact<T>? Latest<T>(bool includeSubclasses = false) => context.Latest<T>(includeSubclasses);

    public IReadOnlyList<Artifact<PendingQuestion>> PendingQuestions() => context.PendingQuestions();

    public bool HasPendingQuestion() => context.HasPendingQuestion();

    public Artifact<PendingQuestion>? LatestPendingQuestion() => context.LatestPendingQuestion();

    public IReadOnlyList<Artifact<PendingAction>> PendingActions() => context.PendingActions();

    public IArtifact? LastDeleted(string id) => context.LastDeleted(id);

    public IReadOnlyList<Relation> Relations(string? sourceId = null, string? relation = null,
        string? targetId = null) => context.Relations(sourceId, relation, targetId);

    public IReadOnlyList<Relation> Incoming(string targetId, string? relation = null) =>
        context.Incoming(targetId, relation);

    public IReadOnlyList<IArtifact> Related(string sourceId, string? relation = null) =>
        context.Related(sourceId, relation);

    public IReadOnlyList<IArtifact> IncomingArtifacts(string targetId, string? relation = null) =>
        context.IncomingArtifacts(targetId, relation);

    public IReadOnlyList<ProvenanceStep> Why(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null) => context.Why(artifact, relations, maxDepth);

    public IReadOnlyList<ProvenanceStep> Why(string artifactId, IEnumerable<string>? relations = null,
        int? maxDepth = null) => context.Why(artifactId, relations, maxDepth);

    public IReadOnlyList<string> Sources(IArtifact artifact, IEnumerable<string>? relations = null,
        int? maxDepth = null) => context.Sources(artifact, relations, maxDepth);

    public IReadOnlyList<Relation> DanglingRelations() => context.DanglingRelations();

    public IReadOnlyList<Commit> Commits => context.Commits;

    public IReadOnlyList<Commit> History() => context.History();

    public IReadOnlyList<ArtifactVersion> VersionHistory(string artifactId) =>
        context.VersionHistory(artifactId);

    public ArtifactVersion? ArtifactVersion(string artifactId, int version) =>
        context.ArtifactVersion(artifactId, version);
}
