namespace Reactifact.KnowledgeExample;

/// <summary>Claim step: split evidence into sentences, score support and flag contradictions.</summary>
internal static class KnowledgeClaimStep
{
    [Node]
    public static Task<Claim?> Verify(
        ArtifactEvent? trigger,
        Changes changes,
        IReadOnlyList<Artifact<Claim>> claims,
        IReadOnlyContext context,
        Progress progress)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("verifier requires a trigger");
        }
        var evidenceArtifact = context.Get<Evidence>(trigger.ArtifactId)
                               ?? throw new InvalidOperationException("verifier trigger is not an Evidence");
        var evidence = evidenceArtifact.Data;
        var doc = KnowledgeCommon.SourceDocOf(context, evidenceArtifact);
        var docText = doc?.Content ?? "";
        progress.Report($"Verifying facts from «{evidence.Source}»...", ProgressKind.Agent,
            new Dictionary<string, object?> { ["source"] = evidence.Source });
        var newItems = KnowledgeCommon.SplitSentences(evidence.Text)
            .Select((sentence, index) => (Id: $"claim:{evidenceArtifact.Id}:{index}", Text: sentence))
            .ToArray();
        if (newItems.Length == 0)
        {
            return Task.FromResult<Claim?>(null);
        }
        var existingClaims = claims.Where(artifact => artifact.Data.QueryId == evidence.QueryId).ToArray();
        var conflicting = new HashSet<string>(StringComparer.Ordinal);
        var existingConflicting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, text) in newItems)
        {
            foreach (var (otherId, otherText) in newItems)
            {
                if (string.CompareOrdinal(id, otherId) >= 0)
                {
                    continue;
                }
                if (KnowledgeCommon.Similarity(text, otherText) >= 0.5 &&
                    KnowledgeCommon.HasNegation(text) != KnowledgeCommon.HasNegation(otherText))
                {
                    conflicting.Add(id);
                    conflicting.Add(otherId);
                }
            }
            foreach (var other in existingClaims)
            {
                if (KnowledgeCommon.Similarity(text, other.Data.Text) >= 0.5 &&
                    KnowledgeCommon.HasNegation(text) != KnowledgeCommon.HasNegation(other.Data.Text))
                {
                    conflicting.Add(id);
                    existingConflicting.Add(other.Id);
                }
            }
        }
        foreach (var (id, sentence) in newItems)
        {
            if (context.Get<Claim>(id) is not null)
            {
                continue;
            }
            var support = KnowledgeCommon.TokenSupport(sentence, docText);
            var confidence = Math.Round(Math.Min(1.0, (0.3 + 0.7 * support) * 0.6 + 0.4 * (evidence.Score > 0 ? evidence.Score : 0.3)), 2);
            var status = support >= 0.6 ? "verified" : support >= 0.35 ? "weak" : "unverified";
            var claim = new Claim(evidence.QueryId, sentence, confidence, status, conflicting.Contains(id));
            changes.Create(claim, id);
            changes.Link(id, Relations.DerivedFrom, evidenceArtifact.Id);
            foreach (var (otherId, otherText) in newItems)
            {
                if (id != otherId &&
                    KnowledgeCommon.Similarity(sentence, otherText) >= 0.5 &&
                    KnowledgeCommon.HasNegation(sentence) != KnowledgeCommon.HasNegation(otherText))
                {
                    changes.Link(id, Relations.ContradictedBy, otherId);
                }
            }
        }
        foreach (var other in existingClaims)
        {
            if (existingConflicting.Contains(other.Id) && !other.Data.Conflict)
            {
                changes.Update(other.Id, other.Data with { Conflict = true });
            }
        }
        return Task.FromResult<Claim?>(null);
    }
}
