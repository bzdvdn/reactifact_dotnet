using System.Globalization;

namespace Reactifact.KnowledgeExample;

/// <summary>Calculation step: aggregate a numeric column of a resolved spreadsheet.</summary>
internal static class KnowledgeCalculateStep
{
    [Node]
    public static Task<Linked<Calculation>?> Run(
        [FromInput("sheet")] Artifact<Spreadsheet> sheetArtifact,
        ResearchTurn turn,
        Progress progress)
    {
        var sheet = sheetArtifact.Data;
        var function = KnowledgeCommon.AggregateIntent(turn.Text);
        if (function is null)
        {
            return Task.FromResult<Linked<Calculation>?>(null);
        }
        var (column, values) = KnowledgeCommon.NumericColumn(sheet);
        if (column is null || values.Count == 0)
        {
            return Task.FromResult<Linked<Calculation>?>(null);
        }
        var value = function switch
        {
            "sum" => values.Sum(),
            "mean" => values.Average(),
            "max" => values.Max(),
            _ => values.Min(),
        };
        value = Math.Round(value, 2);
        var label = function switch
        {
            "sum" => "Sum",
            "mean" => "Mean",
            "max" => "Maximum",
            _ => "Minimum",
        };
        var description = $"{label} over column «{column}» ({values.Count} rows, {sheet.SourceId}:{sheet.Path})";
        progress.Report($"Computing: {description} = {value.ToString("0.##", CultureInfo.InvariantCulture)}",
            ProgressKind.Agent, new Dictionary<string, object?> { ["path"] = sheet.Path });
        var calculation = new Calculation(sheet.QueryId, description, value, column, values.Count);
        return Task.FromResult<Linked<Calculation>?>(
            new Linked<Calculation>(
                calculation,
                $"calc:{sheet.QueryId}:{sheetArtifact.Id}",
                new ProvenanceLink(Relations.DerivedFrom, sheetArtifact.Id)));
    }
}
