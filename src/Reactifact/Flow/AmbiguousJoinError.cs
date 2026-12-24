namespace Reactifact;

/// <summary>
/// More than one artifact of a required type matches one join key. Raised
/// before the joined node commits unless the join opts into an explicit
/// policy (<see cref="JoinDuplicatePolicy.LatestBy(Func{IArtifact, object?})"/>
/// or <see cref="JoinDuplicatePolicy.FromSelector"/>). Carries a replay handle:
/// join key/type, candidates, node/event, run/generation and state fingerprint.
/// </summary>
public sealed class AmbiguousJoinError : Exception
{
    /// <summary>Creates an ambiguous join error with optional execution/replay context.</summary>
    public AmbiguousJoinError(
        string key,
        string artifactType,
        IEnumerable<JoinCandidate> candidates,
        string agent = "",
        string eventType = "",
        string eventArtifactId = "",
        string runId = "",
        int generation = 0,
        int? contextVersion = null,
        string contextSha256 = "",
        string policy = "error")
        : base(BuildMessage(key, artifactType, candidates))
    {
        ArgumentNullException.ThrowIfNull(candidates);
        Key = key;
        ArtifactType = artifactType;
        Candidates = candidates.ToArray();
        Agent = agent;
        EventType = eventType;
        EventArtifactId = eventArtifactId;
        RunId = runId;
        Generation = generation;
        ContextVersion = contextVersion;
        ContextSha256 = contextSha256;
        Policy = policy;
    }

    /// <summary>Join key that matched multiple artifacts.</summary>
    public string Key { get; }

    /// <summary>Artifact type name (payload CLR type name).</summary>
    public string ArtifactType { get; }

    /// <summary>Matching artifacts with versions and content hashes.</summary>
    public IReadOnlyList<JoinCandidate> Candidates { get; }

    /// <summary>Candidate artifact ids in match order.</summary>
    public IReadOnlyList<string> CandidateIds => Candidates.Select(candidate => candidate.ArtifactId).ToArray();

    /// <summary>Node/agent whose join resolution failed.</summary>
    public string Agent { get; }

    /// <summary>Triggering event type, for example <c>artifact_created</c>.</summary>
    public string EventType { get; }

    /// <summary>Triggering event artifact id.</summary>
    public string EventArtifactId { get; }

    /// <summary>Runtime run id.</summary>
    public string RunId { get; }

    /// <summary>Runtime generation number.</summary>
    public int Generation { get; }

    /// <summary>Context version recorded at failure time.</summary>
    public int? ContextVersion { get; }

    /// <summary>Context state fingerprint recorded at failure time.</summary>
    public string ContextSha256 { get; }

    /// <summary>Join duplicate policy name (<c>error</c> by default).</summary>
    public string Policy { get; }

    internal Type? ArtifactClrType { get; init; }

    internal Func<object, string?>? KeySelector { get; init; }

    internal static AmbiguousJoinError FromArtifacts(
        string key,
        IReadOnlyList<IArtifact> artifacts,
        string policy = "error")
    {
        var candidates = artifacts.Select(artifact => new JoinCandidate
        {
            ArtifactId = artifact.Id,
            ArtifactType = artifact.DataType.Name,
            Version = artifact.Version,
            ContentHash = artifact.ContentHash,
        }).ToArray();
        return new AmbiguousJoinError(
            key,
            artifacts.Count > 0 ? artifacts[0].DataType.Name : "",
            candidates,
            policy: policy);
    }

    internal AmbiguousJoinError WithArtifactTarget(Type artifactType, Func<object, string?>? keySelector) =>
        new(
            Key,
            ArtifactType,
            Candidates,
            Agent,
            EventType,
            EventArtifactId,
            RunId,
            Generation,
            ContextVersion,
            ContextSha256,
            Policy)
        {
            ArtifactClrType = artifactType,
            KeySelector = keySelector,
        };

    /// <summary>Returns a copy enriched with execution/replay context.</summary>
    public AmbiguousJoinError WithContext(
        string agent = "",
        string eventType = "",
        string eventArtifactId = "",
        string runId = "",
        int generation = 0,
        int? contextVersion = null,
        string contextSha256 = "")
    {
        return new AmbiguousJoinError(
            Key,
            ArtifactType,
            Candidates,
            !string.IsNullOrEmpty(agent) ? agent : Agent,
            !string.IsNullOrEmpty(eventType) ? eventType : EventType,
            !string.IsNullOrEmpty(eventArtifactId) ? eventArtifactId : EventArtifactId,
            !string.IsNullOrEmpty(runId) ? runId : RunId,
            generation != 0 ? generation : Generation,
            contextVersion ?? ContextVersion,
            !string.IsNullOrEmpty(contextSha256) ? contextSha256 : ContextSha256,
            Policy)
        {
            ArtifactClrType = ArtifactClrType,
            KeySelector = KeySelector,
        };
    }

    /// <summary>Returns the replay-handle payload as a JSON-safe dictionary.</summary>
    public Dictionary<string, object?> ToDictionary() => new()
    {
        ["error"] = nameof(AmbiguousJoinError),
        ["message"] = Message,
        ["artifactType"] = ArtifactType,
        ["key"] = Key,
        ["candidates"] = Candidates.Select(candidate => new Dictionary<string, object?>
        {
            ["artifactId"] = candidate.ArtifactId,
            ["artifactType"] = candidate.ArtifactType,
            ["version"] = candidate.Version,
            ["contentHash"] = candidate.ContentHash,
        }).ToArray(),
        ["candidateIds"] = CandidateIds,
        ["agent"] = Agent,
        ["eventType"] = EventType,
        ["eventArtifactId"] = EventArtifactId,
        ["runId"] = RunId,
        ["generation"] = Generation,
        ["contextVersion"] = ContextVersion,
        ["contextSha256"] = ContextSha256,
        ["policy"] = Policy,
    };

    private static string BuildMessage(string key, string artifactType, IEnumerable<JoinCandidate> candidates)
    {
        var ids = string.Join(", ", candidates.Select(candidate => candidate.ArtifactId));
        return $"ambiguous join for {artifactType} key='{key}': multiple artifacts match ({ids}); " +
               "use a stable id per business entity or an explicit join duplicate policy";
    }
}
