using System.Globalization;

namespace Reactifact.FinTechAuditExample;

/// <summary>Typed steps for the FinTech audit flow.</summary>
internal sealed class FinTechAuditSteps(string dataDir)
{
    [Node]
    public async Task<NodeOutput<Table>> Materialize(
        Artifact<Question> question,
        Changes changes,
        CancellationToken cancellationToken)
    {
        var data = dataDir;
        var docsSource = new FileSystemSource(data, "docs", extensions: [".md"]);
        var tablesSource = new CsvSource(data, "tables");
        var transactions = await ResolveCapturedAsync(
            changes, tablesSource, "transactions.csv", "doc:transactions.csv", question.Id, cancellationToken).ConfigureAwait(false);
        var budget = await ResolveCapturedAsync(
            changes, tablesSource, "budget.csv", "doc:budget.csv", question.Id, cancellationToken).ConfigureAwait(false);
        var policy = await ResolveCapturedAsync(
            changes, docsSource, "policy.md", "doc:policy.md", question.Id, cancellationToken).ConfigureAwait(false);

        var transactionsTable = AssertTable(transactions.Content, "transactions.csv");
        var budgetTable = AssertTable(budget.Content, "budget.csv");
        changes.Create(new Table(transactionsTable.Columns, transactionsTable.Rows, "transactions.csv"), "doc:transactions.csv");
        changes.Create(new Table(budgetTable.Columns, budgetTable.Rows, "budget.csv"), "doc:budget.csv");
        changes.Create(new Policy((string)policy.Content!, "policy.md"), "doc:policy.md");
        changes.Link("doc:transactions.csv", Relations.DerivedFrom, question.Id);
        changes.Link("doc:budget.csv", Relations.DerivedFrom, question.Id);
        changes.Link("doc:policy.md", Relations.DerivedFrom, question.Id);
        changes.Link("doc:transactions.csv", Relations.ExtractedFrom, "capture:doc:transactions.csv");
        changes.Link("doc:budget.csv", Relations.ExtractedFrom, "capture:doc:budget.csv");
        changes.Link("doc:policy.md", Relations.ExtractedFrom, "capture:doc:policy.md");
        return NodeOutput<Table>.None;
    }

    [Node]
    public static NodeOutput<Spend> ComputeSpend(Artifact<Table> table, Artifact<Question> question)
    {
        var total = 0.0;
        var byMonth = new Dictionary<string, double>(StringComparer.Ordinal);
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
            new ProvenanceLink(Relations.CalculatedFrom, table.Id),
            new ProvenanceLink(Relations.DerivedFrom, question.Id));
    }

    [Node]
    public static NodeOutput<Variance> ComputeVariance(
        Artifact<Spend> spend,
        Artifact<Question> question,
        IReadOnlyContext context)
    {
        var budgetTable = context.List<Table>().FirstOrDefault(t => t.Data.Locator == "budget.csv");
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
            new Variance(spend.Data.Category, actual, budget.Value, pct, FinTechAuditExample.Threshold, Math.Abs(pct) <= FinTechAuditExample.Threshold),
            id: $"variance:{question.Id}",
            new ProvenanceLink(Relations.CalculatedFrom, spend.Id),
            new ProvenanceLink(Relations.CalculatedFrom, budgetTable.Id),
            new ProvenanceLink(Relations.DerivedFrom, question.Id));
    }

    [Node]
    public static NodeOutput<AuditAnswer> BuildAnswer(
        Artifact<Variance> variance,
        Artifact<Question> question,
        IReadOnlyContext context)
    {
        var v = variance.Data;
        var verdict = v.WithinPolicy ? "is within" : "exceeds";
        var text =
            $"Q2 {v.Category} spend was ${v.Actual.ToString("N0", CultureInfo.InvariantCulture)} against a " +
            $"${v.Budget.ToString("N0", CultureInfo.InvariantCulture)} budget " +
            $"({v.Pct.ToString("+0.0%;-0.0%", CultureInfo.InvariantCulture)}) — " +
            $"{verdict} the {v.Threshold.ToString("0%", CultureInfo.InvariantCulture)} policy threshold.";
        if (!v.WithinPolicy)
        {
            text += " CFO approval is required before the quarter is closed.";
        }
        var citations = new List<string>();
        void AddLocator(IArtifact artifact)
        {
            if (artifact.Data is Table table && !citations.Contains(table.Locator, StringComparer.Ordinal))
            {
                citations.Add(table.Locator);
            }
            else if (artifact.Data is Policy policy && !citations.Contains(policy.Locator, StringComparer.Ordinal))
            {
                citations.Add(policy.Locator);
            }
        }
        foreach (var rel in context.Relations(sourceId: variance.Id))
        {
            if (rel.RelationName == Relations.CalculatedFrom && context.Get(rel.TargetId) is { } target)
            {
                AddLocator(target);
            }
        }
        foreach (var table in context.List<Table>())
        {
            AddLocator(table);
        }
        foreach (var policy in context.List<Policy>())
        {
            AddLocator(policy);
        }
        citations.Sort(StringComparer.Ordinal);
        var links = new List<ProvenanceLink> { new(Relations.SupportedBy, variance.Id) };
        links.AddRange(context.Related(variance.Id, Relations.CalculatedFrom)
            .Select(item => new ProvenanceLink(Relations.SupportedBy, item.Id)));
        links.AddRange(context.List<Policy>().Select(policy => new ProvenanceLink(Relations.SupportedBy, policy.Id)));
        links.Add(new ProvenanceLink(Relations.DerivedFrom, question.Id));
        return NodeOutput.Create(
            new AuditAnswer(
                text,
                new Dictionary<string, double>
                {
                    ["actual"] = v.Actual,
                    ["budget"] = v.Budget,
                    ["pct"] = v.Pct,
                },
                citations),
            id: $"auditanswer:{question.Id}",
            links: [.. links]);
    }

    private static async Task<ResolvedSource> ResolveCapturedAsync(
        Changes changes,
        ISource source,
        string locator,
        string docId,
        string questionId,
        CancellationToken cancellationToken)
    {
        var reference = new SourceRef
        {
            SourceId = source.SourceId,
            Locator = locator,
            QueryId = questionId,
        };
        var resolution = await source.ResolveCapturedAsync(reference, cancellationToken).ConfigureAwait(false);
        var capture = Capture.Build(
            sourceId: source.SourceId,
            locator: locator,
            resolution: resolution,
            extractor: source.CaptureIdentity(reference),
            retrieval: new Dictionary<string, object?>
            {
                ["source_id"] = source.SourceId,
                ["locator"] = locator,
            });
        var captureId = $"capture:{docId}";
        changes.Create(capture, captureId);
        changes.Link(captureId, Relations.DerivedFrom, questionId);
        return resolution;
    }

    private static SourceTable AssertTable(object? content, string locator) =>
        content as SourceTable
        ?? throw new InvalidOperationException($"source did not resolve a table for {locator}");

    private static string? Cell(Table table, IReadOnlyList<string> row, string column)
    {
        var index = -1;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (table.Columns[i] == column)
            {
                index = i;
                break;
            }
        }
        return index >= 0 && index < row.Count ? row[index] : null;
    }
}
