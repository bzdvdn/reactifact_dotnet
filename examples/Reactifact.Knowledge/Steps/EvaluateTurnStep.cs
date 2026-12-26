namespace Reactifact.KnowledgeExample;

/// <summary>Readiness step: mark a research turn answerable or insufficient once dependencies settle.</summary>
internal static class KnowledgeEvaluateTurnStep
{
    [Node]
    public static Task<ResearchTurn?> Run(
        [FromInput("turn")] Artifact<ResearchTurn>? turnArtifact,
        IReadOnlyList<Artifact<SourceRef>> refs,
        IReadOnlyList<Artifact<TypedDoc>> docs,
        IReadOnlyList<Artifact<Spreadsheet>> sheets,
        IReadOnlyList<Artifact<Evidence>> evidences,
        IReadOnlyList<Artifact<Claim>> claims,
        IReadOnlyList<Artifact<Calculation>> calculations,
        IReadOnlyList<Artifact<SearchDone>> searches,
        Changes changes,
        IReadOnlyContext context,
        Progress progress)
    {
        if (turnArtifact is null || turnArtifact.Data.Status is "answered" or "insufficient")
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        var queryId = turnArtifact.Data.QueryId;
        var searchDone = searches.Count > 0;
        if (searchDone && refs.Count == 0)
        {
            progress.Report("Research status: researching → insufficient", ProgressKind.Agent,
                new Dictionary<string, object?> { ["query_id"] = queryId });
            changes.Update(turnArtifact.Id, turnArtifact.Data with { Status = "insufficient" });
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (refs.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        var textRefs = refs.Where(item => !KnowledgeCommon.IsStructured(item.Data)).ToArray();
        var tableRefs = refs.Where(item => KnowledgeCommon.IsStructured(item.Data)).ToArray();

        bool HasDoc(Artifact<SourceRef> reference) => docs.Any(doc =>
            string.Equals(doc.Data.SourceId, reference.Data.SourceId, StringComparison.Ordinal) &&
            string.Equals(doc.Data.Path, reference.Data.Locator, StringComparison.Ordinal));
        bool HasSheet(Artifact<SourceRef> reference) => sheets.Any(sheet =>
            string.Equals(sheet.Data.SourceId, reference.Data.SourceId, StringComparison.Ordinal) &&
            string.Equals(sheet.Data.Path, reference.Data.Locator, StringComparison.Ordinal));
        if (textRefs.Any(reference => !HasDoc(reference)) || tableRefs.Any(reference => !HasSheet(reference)))
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (docs.Count > 0)
        {
            if (evidences.Count < docs.Count || claims.Count == 0)
            {
                return Task.FromResult<ResearchTurn?>(null);
            }
            var claimSources = claims.SelectMany(claim => context.Related(claim.Id, Relations.DerivedFrom)
                    .Select(related => related.Id))
                .ToHashSet(StringComparer.Ordinal);
            if (evidences.Any(evidence => !claimSources.Contains(evidence.Id)))
            {
                return Task.FromResult<ResearchTurn?>(null);
            }
        }
        if (KnowledgeCommon.AggregateIntent(turnArtifact.Data.Text) is not null && sheets.Count > 0 && calculations.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        if (evidences.Count == 0 && calculations.Count == 0)
        {
            return Task.FromResult<ResearchTurn?>(null);
        }
        progress.Report("Research status: researching → answerable", ProgressKind.Agent,
            new Dictionary<string, object?> { ["query_id"] = queryId });
        changes.Update(turnArtifact.Id, turnArtifact.Data with { Status = "answerable" });
        return Task.FromResult<ResearchTurn?>(null);
    }
}
