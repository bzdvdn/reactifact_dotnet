namespace Reactifact.KnowledgeExample;

/// <summary>Resolver steps: turn SourceRef matches into typed documents or spreadsheets.</summary>
internal static class KnowledgeResolveSteps
{
    [Node]
    public static async Task<Linked<TypedDoc>?> ResolveText(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("resolver requires a trigger");
        }
        var refArtifact = context.Get<SourceRef>(trigger.ArtifactId);
        if (refArtifact is null)
        {
            return null;
        }
        var reference = refArtifact.Data;
        var source = resources.GetSource(reference.SourceId);
        if (source is null)
        {
            return null;
        }
        progress.Report($"Reading document «{reference.Locator}» from {reference.SourceId}...",
            ProgressKind.Agent, new Dictionary<string, object?>
            {
                ["source"] = reference.SourceId,
                ["path"] = reference.Locator,
            });
        object? content;
        try
        {
            content = await source.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
        var doc = new TypedDoc(reference.SourceId, reference.Locator, content?.ToString() ?? "",
            reference.QueryId, reference.Score ?? 0.0);
        return new Linked<TypedDoc>(
            doc,
            $"resolved:{refArtifact.Id}",
            new ProvenanceLink(Relations.ResolvedFrom, refArtifact.Id));
    }

    [Node]
    public static async Task<Linked<Spreadsheet>?> ResolveTable(
        ArtifactEvent? trigger,
        IReadOnlyContext context,
        RuntimeResources resources,
        Progress progress,
        CancellationToken cancellationToken)
    {
        if (trigger is null)
        {
            throw new InvalidOperationException("table resolver requires a trigger");
        }
        var refArtifact = context.Get<SourceRef>(trigger.ArtifactId);
        if (refArtifact is null)
        {
            return null;
        }
        var reference = refArtifact.Data;
        var source = resources.GetSource(reference.SourceId);
        if (source is null)
        {
            return null;
        }
        progress.Report($"Reading spreadsheet «{reference.Locator}» from {reference.SourceId}...",
            ProgressKind.Agent, new Dictionary<string, object?>
            {
                ["source"] = reference.SourceId,
                ["path"] = reference.Locator,
            });
        object? payload;
        try
        {
            payload = await source.ResolveAsync(reference, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
        var table = payload as SourceTable;
        var sheet = new Spreadsheet(
            reference.SourceId,
            reference.Locator,
            table?.Columns ?? [],
            table?.Rows ?? [],
            reference.QueryId);
        return new Linked<Spreadsheet>(
            sheet,
            $"sheet:{reference.StableId()}",
            new ProvenanceLink(Relations.MaterializedFrom, refArtifact.Id));
    }
}
