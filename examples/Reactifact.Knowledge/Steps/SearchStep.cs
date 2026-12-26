namespace Reactifact.KnowledgeExample;

/// <summary>Search step: fan out the research query across registered sources once per turn.</summary>
internal static class KnowledgeSearchStep
{
    [Node]
    public static async Task<SearchDone?> Run(
        ResearchTurn turn,
        IReadOnlyList<Artifact<SearchDone>> searches,
        Changes changes,
        Progress progress,
        RuntimeResources resources,
        CancellationToken cancellationToken)
    {
        if (searches.Count > 0)
        {
            return null;
        }
        var references = await SourceSearch.SearchAsync(
            resources,
            turn.Text,
            turn.QueryId,
            limit: KnowledgeCommon.ScoutLimit,
            onStart: sourceId => progress.Report($"Searching for information in source «{sourceId}»...",
                ProgressKind.Agent, new Dictionary<string, object?> { ["source"] = sourceId }),
            onCount: (sourceId, count) => progress.Report($"Found {count} matches in «{sourceId}»",
                ProgressKind.Agent, new Dictionary<string, object?> { ["source"] = sourceId, ["count"] = count }),
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var reference in references)
        {
            changes.Create(reference, SourceSearch.SourceRefId(reference, turn.QueryId));
        }
        return new SearchDone(turn.QueryId);
    }
}
