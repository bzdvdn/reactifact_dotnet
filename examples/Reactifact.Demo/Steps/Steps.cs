using System.Globalization;

namespace Reactifact.Demo;

/// <summary>Typed steps for the spend-audit demo pipeline.</summary>
internal static class DemoSteps
{
    [Node]
    public static NodeOutput<Spend> ComputeSpend(Artifact<Table> table, Artifact<Question> question)
    {
        var total = 0.0;
        var byMonth = new Dictionary<string, double>();
        foreach (var row in table.Data.Rows)
        {
            if (Cell(table.Data, row, "category") != "cloud")
            {
                continue;
            }
            var amount = Cell(table.Data, row, "amount_usd");
            var month = Cell(table.Data, row, "month");
            if (amount is null || month is null)
            {
                continue;
            }
            var value = double.Parse(amount, CultureInfo.InvariantCulture);
            total += value;
            byMonth[month] = byMonth.GetValueOrDefault(month) + value;
        }
        return NodeOutput.Create(
            new Spend("cloud", total, byMonth),
            id: $"spend:{question.Id}",
            links:
            [
                new ProvenanceLink(Relations.CalculatedFrom, table),
                new ProvenanceLink(Relations.DerivedFrom, question),
            ]);
    }

    [Node]
    public static NodeOutput<Variance> ComputeVariance(
        Artifact<Spend> spend,
        Artifact<Question> question,
        IReadOnlyList<Artifact<Table>> tables)
    {
        var budgetTable = tables.FirstOrDefault(table => table.Data.Locator == "budget.csv");
        if (budgetTable is null)
        {
            return NodeOutput<Variance>.None;
        }
        double? budget = null;
        foreach (var row in budgetTable.Data.Rows)
        {
            if (Cell(budgetTable.Data, row, "category") == spend.Data.Category)
            {
                var raw = Cell(budgetTable.Data, row, "budget_usd");
                budget = raw is null ? null : double.Parse(raw, CultureInfo.InvariantCulture);
                break;
            }
        }
        if (budget is null)
        {
            return NodeOutput<Variance>.None;
        }
        var actual = spend.Data.Total;
        var pct = budget.Value == 0 ? 0.0 : (actual - budget.Value) / budget.Value;
        return NodeOutput.Create(
            new Variance(
                spend.Data.Category,
                actual,
                budget.Value,
                pct,
                DemoPipeline.Threshold,
                Math.Abs(pct) <= DemoPipeline.Threshold),
            id: $"variance:{question.Id}",
            links:
            [
                new ProvenanceLink(Relations.CalculatedFrom, spend),
                new ProvenanceLink(Relations.CalculatedFrom, budgetTable),
                new ProvenanceLink(Relations.DerivedFrom, question),
            ]);
    }

    [Node]
    public static NodeOutput<Answer> Answer(
        Artifact<Variance> variance,
        Artifact<Question> question,
        Artifact<Policy> policy,
        IReadOnlyContext context)
    {
        var v = variance.Data;
        var verdict = v.WithinPolicy ? "is within" : "exceeds";
        var text =
            $"Q2 {v.Category} spend was {FormatMoney(v.Actual)} against a " +
            $"{FormatMoney(v.Budget)} budget ({v.Pct.ToString("+0.0%;-0.0%", CultureInfo.InvariantCulture)}) — " +
            $"{verdict} the {v.Threshold.ToString("0%", CultureInfo.InvariantCulture)} policy threshold.";
        if (!v.WithinPolicy)
        {
            text += " CFO approval is required before the quarter is closed.";
        }
        var citations = context.Sources(variance).ToList();
        if (!citations.Contains(policy.Data.Locator))
        {
            citations.Add(policy.Data.Locator);
        }
        var supported = new List<IArtifact> { variance };
        supported.AddRange(context.Related(variance.Id, Relations.CalculatedFrom));
        supported.Add(policy);
        var links = supported.Select(artifact => new ProvenanceLink(Relations.SupportedBy, artifact)).ToList();
        links.Add(new ProvenanceLink(Relations.DerivedFrom, question));
        return NodeOutput.Create(
            new Answer(
                text,
                new Dictionary<string, double>
                {
                    ["actual"] = v.Actual,
                    ["budget"] = v.Budget,
                    ["pct"] = v.Pct,
                },
                citations),
            id: $"answer:{question.Id}",
            links: [.. links]);
    }

    private static string? Cell(Table table, List<string> row, string column)
    {
        var index = table.Columns.IndexOf(column);
        return index >= 0 && index < row.Count ? row[index] : null;
    }

    private static string FormatMoney(double value) =>
        "$" + value.ToString("N0", CultureInfo.InvariantCulture);
}
