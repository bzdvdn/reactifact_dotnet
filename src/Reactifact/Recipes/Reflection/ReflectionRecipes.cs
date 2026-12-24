namespace Reactifact;

/// <summary>Mounts generate → critique → rewrite → finalize wiring on typed flows.</summary>
public static class ReflectionRecipes
{
    /// <summary>
    /// Mounts the reflection loop on <paramref name="flow"/> and returns the
    /// final port. Draft artifact id is <c>draft:{topicId}</c> (updated in
    /// place), review ids are <c>review:{draftId}:{round}</c>, and final id is
    /// <c>final:{topicId}</c> linked <c>based_on</c> to the draft.
    /// </summary>
    public static Port<TFinal> AddReflectionLoop<TTopic, TDraft, TReview, TFinal>(
        this Flow flow,
        ReflectionLoop<TTopic, TDraft, TReview, TFinal> loop,
        Port<TTopic> source,
        string name = "reflection")
        where TTopic : notnull
        where TDraft : notnull, IReflectionDraft
        where TReview : notnull, IReflectionReview
        where TFinal : notnull, IReflectionFinal
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (loop.MaxRounds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(loop), "MaxRounds must be >= 0");
        }
        if (double.IsNaN(loop.AcceptAt) || loop.AcceptAt < 0 || loop.AcceptAt > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(loop), "AcceptAt must be in 0..1");
        }

        flow.Node<TDraft>(
            $"{name}:draft",
            async ctx =>
            {
                var topicArt = ctx.Get<TTopic>("topic_art");
                var draftId = $"draft:{topicArt.Id}";
                if (ctx.Context.Get(draftId) is not null)
                {
                    return NodeOutput<TDraft>.None;
                }
                var data = await loop.DraftAsync(ctx, topicArt, ctx.CancellationToken).ConfigureAwait(false);
                ctx.Changes.Create(data, draftId);
                ctx.Changes.Link(draftId, "from_topic", topicArt.Id);
                return NodeOutput<TDraft>.None;
            },
            Inputs.Of(("topic_art", source.Created())),
            provenance: null);

        var activeDraft = flow.Watch<TDraft>()
            .Where(draft => string.Equals(draft.Status, loop.DraftStatus, StringComparison.Ordinal));
        var critic = flow.Node<TReview>(
            $"{name}:critic",
            async ctx =>
            {
                var draftArt = ctx.Get<TDraft>("draft_art");
                var topicId = ResolveTopicId(draftArt);
                if (topicId is null || ctx.Context.Get<TDraft>($"draft:{topicId}") is not { } stored ||
                    !string.Equals(stored.Data.Status, loop.DraftStatus, StringComparison.Ordinal))
                {
                    return NodeOutput<TReview>.None;
                }
                var reviewId = $"review:{stored.Id}:{stored.Data.Round}";
                if (ctx.Context.Get(reviewId) is not null)
                {
                    return NodeOutput<TReview>.None;
                }
                var (score, feedback) = await loop.CritiqueAsync(ctx, stored, ctx.CancellationToken).ConfigureAwait(false);
                score = Math.Clamp(score, 0.0, 1.0);
                var review = loop.CreateReview(topicId, stored.Data.Round, score, feedback);
                ctx.Changes.Create(review, reviewId);
                ctx.Changes.Link(reviewId, "reviews", stored.Id);
                if (score >= loop.AcceptAt)
                {
                    ctx.Changes.Update(stored.Id, loop.MarkAccepted(stored.Data));
                }
                return NodeOutput<TReview>.None;
            },
            Inputs.Of(("draft_art", activeDraft)),
            provenance: null);

        flow.Node<TDraft>(
            $"{name}:rewrite",
            async ctx =>
            {
                var reviewArt = ctx.Get<TReview>("review_art");
                var topicId = reviewArt.Data.TopicId;
                if (string.IsNullOrWhiteSpace(topicId) ||
                    ctx.Context.Get<TDraft>($"draft:{topicId}") is not { } stored)
                {
                    return NodeOutput<TDraft>.None;
                }
                if (!string.Equals(stored.Data.Status, loop.DraftStatus, StringComparison.Ordinal) ||
                    stored.Data.Round + 1 > loop.MaxRounds ||
                    reviewArt.Data.Round != stored.Data.Round)
                {
                    return NodeOutput<TDraft>.None;
                }
                var improved = await loop.RewriteAsync(
                    ctx,
                    stored,
                    reviewArt.Data.Feedback,
                    stored.Data.Round + 1,
                    ctx.CancellationToken).ConfigureAwait(false);
                ctx.Changes.Update(stored.Id, improved);
                return NodeOutput<TDraft>.None;
            },
            Inputs.Of(("review_art", critic.Created)),
            provenance: null);

        var doneDraft = flow.Watch<TDraft>()
            .Where(draft =>
                string.Equals(draft.Status, loop.AcceptedStatus, StringComparison.Ordinal) ||
                draft.Round >= loop.MaxRounds);
        var finalizer = flow.Node<TFinal>(
            $"{name}:finalize",
            async ctx =>
            {
                var draftArt = ctx.Get<TDraft>("draft_art");
                var topicId = ResolveTopicId(draftArt);
                if (topicId is null || ctx.Context.Get<TDraft>($"draft:{topicId}") is not { } stored)
                {
                    return NodeOutput<TFinal>.None;
                }
                var finalId = $"final:{topicId}";
                if (ctx.Context.Get(finalId) is not null)
                {
                    return NodeOutput<TFinal>.None;
                }
                var status = stored.Data.Status;
                var round = stored.Data.Round;
                if (!string.Equals(status, loop.AcceptedStatus, StringComparison.Ordinal) && round < loop.MaxRounds)
                {
                    return NodeOutput<TFinal>.None;
                }
                var data = await loop.FinishAsync(ctx, stored, ctx.CancellationToken).ConfigureAwait(false);
                ctx.Changes.Create(data, finalId);
                ctx.Changes.Link(finalId, "based_on", stored.Id);
                return NodeOutput<TFinal>.None;
            },
            Inputs.Of(("draft_art", doneDraft)),
            provenance: null);

        var finalPort = finalizer.Created;
        flow.Output(finalPort);
        return finalPort;
    }

    /// <summary>Mounts the reflection loop from a node handle's created port.</summary>
    public static Port<TFinal> AddReflectionLoop<TTopic, TDraft, TReview, TFinal>(
        this Flow flow,
        ReflectionLoop<TTopic, TDraft, TReview, TFinal> loop,
        NodeHandle<TTopic> source,
        string name = "reflection")
        where TTopic : notnull
        where TDraft : notnull, IReflectionDraft
        where TReview : notnull, IReflectionReview
        where TFinal : notnull, IReflectionFinal
    {
        ArgumentNullException.ThrowIfNull(source);
        return flow.AddReflectionLoop(loop, source.Created, name);
    }

    private static string? ResolveTopicId<TDraft>(Artifact<TDraft> draft)
        where TDraft : IReflectionDraft
    {
        if (!string.IsNullOrWhiteSpace(draft.Data.TopicId))
        {
            return draft.Data.TopicId;
        }
        return draft.Id.StartsWith("draft:", StringComparison.Ordinal) ? draft.Id["draft:".Length..] : null;
    }
}
