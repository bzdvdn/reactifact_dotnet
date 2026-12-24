namespace Reactifact;

/// <summary>
/// Domain hooks for the generate → critique → rewrite → finalize recipe.
/// One draft artifact per topic is updated in place; one review artifact is
/// appended per round as an audit trail.
/// </summary>
/// <typeparam name="TTopic">Topic artifact payload type.</typeparam>
/// <typeparam name="TDraft">Draft artifact payload type.</typeparam>
/// <typeparam name="TReview">Critique review artifact payload type.</typeparam>
/// <typeparam name="TFinal">Final artifact payload type.</typeparam>
public abstract class ReflectionLoop<TTopic, TDraft, TReview, TFinal>
    where TTopic : notnull
    where TDraft : notnull, IReflectionDraft
    where TReview : notnull, IReflectionReview
    where TFinal : notnull, IReflectionFinal
{
    /// <summary>Score threshold at which a draft is accepted (default 0.8).</summary>
    public double AcceptAt { get; init; } = 0.8;

    /// <summary>Maximum rewrite rounds before finalizing anyway (default 2).</summary>
    public int MaxRounds { get; init; } = 2;

    /// <summary>Status value of an active draft (default <c>draft</c>).</summary>
    public string DraftStatus { get; init; } = "draft";

    /// <summary>Status value of an accepted draft (default <c>accepted</c>).</summary>
    public string AcceptedStatus { get; init; } = "accepted";

    /// <summary>Creates the initial draft for a topic (round 0, status <see cref="DraftStatus"/>).</summary>
    public abstract ValueTask<TDraft> DraftAsync(
        NodeContext context,
        Artifact<TTopic> topic,
        CancellationToken cancellationToken = default);

    /// <summary>Returns a score in 0..1 and actionable feedback for the draft.</summary>
    public abstract ValueTask<(double Score, string Feedback)> CritiqueAsync(
        NodeContext context,
        Artifact<TDraft> draft,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Rewrites the draft using feedback. Return a new payload with
    /// <see cref="IReflectionDraft.Round"/> set to <paramref name="nextRound"/>
    /// and status <see cref="DraftStatus"/>.
    /// </summary>
    public abstract ValueTask<TDraft> RewriteAsync(
        NodeContext context,
        Artifact<TDraft> draft,
        string feedback,
        int nextRound,
        CancellationToken cancellationToken = default);

    /// <summary>Builds the final artifact from the accepted or round-capped draft.</summary>
    public abstract ValueTask<TFinal> FinishAsync(
        NodeContext context,
        Artifact<TDraft> draft,
        CancellationToken cancellationToken = default);

    /// <summary>Creates the review payload for a critique score and feedback.</summary>
    public abstract TReview CreateReview(string topicId, int round, double score, string feedback);

    /// <summary>Returns a copy of the draft marked with <see cref="AcceptedStatus"/>.</summary>
    public abstract TDraft MarkAccepted(TDraft draft);

    /// <summary>Builds a loop from delegates.</summary>
    public static ReflectionLoop<TTopic, TDraft, TReview, TFinal> FromFuncs(
        Func<NodeContext, Artifact<TTopic>, CancellationToken, ValueTask<TDraft>> draft,
        Func<NodeContext, Artifact<TDraft>, CancellationToken, ValueTask<(double Score, string Feedback)>> critique,
        Func<NodeContext, Artifact<TDraft>, string, int, CancellationToken, ValueTask<TDraft>> rewrite,
        Func<NodeContext, Artifact<TDraft>, CancellationToken, ValueTask<TFinal>> finish,
        Func<string, int, double, string, TReview> createReview,
        Func<TDraft, TDraft> markAccepted,
        double acceptAt = 0.8,
        int maxRounds = 2,
        string draftStatus = "draft",
        string acceptedStatus = "accepted")
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(critique);
        ArgumentNullException.ThrowIfNull(rewrite);
        ArgumentNullException.ThrowIfNull(finish);
        ArgumentNullException.ThrowIfNull(createReview);
        ArgumentNullException.ThrowIfNull(markAccepted);
        return new DelegateReflectionLoop(draft, critique, rewrite, finish, createReview, markAccepted)
        {
            AcceptAt = acceptAt,
            MaxRounds = maxRounds,
            DraftStatus = draftStatus,
            AcceptedStatus = acceptedStatus,
        };
    }

    private sealed class DelegateReflectionLoop(
        Func<NodeContext, Artifact<TTopic>, CancellationToken, ValueTask<TDraft>> draft,
        Func<NodeContext, Artifact<TDraft>, CancellationToken, ValueTask<(double Score, string Feedback)>> critique,
        Func<NodeContext, Artifact<TDraft>, string, int, CancellationToken, ValueTask<TDraft>> rewrite,
        Func<NodeContext, Artifact<TDraft>, CancellationToken, ValueTask<TFinal>> finish,
        Func<string, int, double, string, TReview> createReview,
        Func<TDraft, TDraft> markAccepted)
        : ReflectionLoop<TTopic, TDraft, TReview, TFinal>
    {
        public override ValueTask<TDraft> DraftAsync(
            NodeContext context,
            Artifact<TTopic> topic,
            CancellationToken cancellationToken = default) => draft(context, topic, cancellationToken);

        public override ValueTask<(double Score, string Feedback)> CritiqueAsync(
            NodeContext context,
            Artifact<TDraft> draftArtifact,
            CancellationToken cancellationToken = default) => critique(context, draftArtifact, cancellationToken);

        public override ValueTask<TDraft> RewriteAsync(
            NodeContext context,
            Artifact<TDraft> draftArtifact,
            string feedback,
            int nextRound,
            CancellationToken cancellationToken = default) => rewrite(context, draftArtifact, feedback, nextRound, cancellationToken);

        public override ValueTask<TFinal> FinishAsync(
            NodeContext context,
            Artifact<TDraft> draftArtifact,
            CancellationToken cancellationToken = default) => finish(context, draftArtifact, cancellationToken);

        public override TReview CreateReview(string topicId, int round, double score, string feedback) =>
            createReview(topicId, round, score, feedback);

        public override TDraft MarkAccepted(TDraft draftArtifact) => markAccepted(draftArtifact);
    }
}
