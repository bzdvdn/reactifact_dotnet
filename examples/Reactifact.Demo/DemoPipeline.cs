using System.Globalization;
using Reactifact;

namespace Reactifact.Demo;

/// <summary>
/// The typed spend-audit pipeline behind the demo: three nodes declare their
/// inputs and outputs, the runtime derives execution order from artifact
/// state, and every answer links back to the rows and policy it rests on.
/// </summary>
public static class DemoPipeline
{
    public const string QuestionText =
        "What is the Q2 cloud spend variance, and does policy require approval?";
    public const double Threshold = 0.10;

    public static readonly List<List<string>> Transactions =
    [
        ["2026-04", "cloud", "12000"],
        ["2026-05", "cloud", "15000"],
        ["2026-06", "cloud", "18000"],
        ["2026-04", "gpu", "8000"],
        ["2026-05", "gpu", "9000"],
        ["2026-06", "gpu", "11000"],
    ];

    public static readonly List<List<string>> BudgetRows = [["cloud", "40000"], ["gpu", "30000"]];

    public const string PolicyText =
        "# Spend policy\n\nAny category more than 10% over its quarterly budget requires CFO\n" +
        "approval before the quarter is closed.\n";

    public static Flow BuildFlow()
    {
        var flow = new Flow("demo");
        var question = flow.Input<Question>();
        var tables = flow.Input<Table>();
        var policy = flow.Input<Policy>();

        var spendPort = flow.Node<Spend>(
            "compute_spend",
            ctx =>
            {
                var table = ctx.Get<Table>("table");
                var q = ctx.Get<Question>("question");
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
                    id: $"spend:{q.Id}",
                    links:
                    [
                        new ProvenanceLink(Relations.CalculatedFrom, table),
                        new ProvenanceLink(Relations.DerivedFrom, q),
                    ]);
            },
            inputs: new Dictionary<string, Port>
            {
                ["table"] = tables.Where(table => table.Locator == "transactions.csv"),
                ["question"] = question.Readonly(),
            },
            provenance: null);

        var variancePort = flow.Node<Variance>(
            "compute_variance",
            ctx =>
            {
                var spend = ctx.Get<Spend>("spend");
                var q = ctx.Get<Question>("question");
                var budgetTable = ctx.GetAll<Table>("tables")
                    .FirstOrDefault(table => table.Data.Locator == "budget.csv");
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
                        Threshold,
                        Math.Abs(pct) <= Threshold),
                    id: $"variance:{q.Id}",
                    links:
                    [
                        new ProvenanceLink(Relations.CalculatedFrom, spend),
                        new ProvenanceLink(Relations.CalculatedFrom, budgetTable),
                        new ProvenanceLink(Relations.DerivedFrom, q),
                    ]);
            },
            inputs: new Dictionary<string, Port>
            {
                ["spend"] = spendPort,
                ["question"] = question.Readonly(),
                ["tables"] = tables.Many().Readonly(),
            },
            provenance: null);

        var answerPort = flow.Node<Answer>(
            "answer",
            ctx =>
            {
                var variance = ctx.Get<Variance>("variance");
                var q = ctx.Get<Question>("question");
                var policyArtifact = ctx.Get<Policy>("policy");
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

                var citations = ctx.Context.Sources(variance).ToList();
                if (!citations.Contains(policyArtifact.Data.Locator))
                {
                    citations.Add(policyArtifact.Data.Locator);
                }
                var supported = new List<IArtifact> { variance };
                supported.AddRange(ctx.Context.Related(variance.Id, Relations.CalculatedFrom));
                supported.Add(policyArtifact);
                var links = supported.Select(artifact => new ProvenanceLink(Relations.SupportedBy, artifact)).ToList();
                links.Add(new ProvenanceLink(Relations.DerivedFrom, q));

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
                    id: $"answer:{q.Id}",
                    links: [.. links]);
            },
            inputs: new Dictionary<string, Port>
            {
                ["variance"] = variancePort,
                ["question"] = question.Readonly(),
                ["policy"] = policy.Readonly(),
            },
            provenance: null);

        flow.Output(answerPort);
        return flow;
    }

    public static Application BuildApp() =>
        BuildFlow().BuildApplication(new RunConfig
        {
            Budget = new Budget { MaxRuns = 20 },
            Traces = true,
        });

    public static Context Seed()
    {
        var context = new Context();
        context.Create(new Question(QuestionText), id: "question");
        context.Create(new Table(["month", "category", "amount_usd"], Transactions, "transactions.csv"),
            id: "transactions");
        context.Create(new Table(["category", "budget_usd"], BudgetRows, "budget.csv"), id: "budget");
        context.Create(new Policy(PolicyText, "policy.md"), id: "policy");
        return context;
    }

    public static async Task<RunResult> RunAsync() => await BuildApp().RunAsync(Seed());

    private static string? Cell(Table table, List<string> row, string column)
    {
        var index = table.Columns.IndexOf(column);
        return index >= 0 && index < row.Count ? row[index] : null;
    }

    private static string FormatMoney(double value) =>
        "$" + value.ToString("N0", CultureInfo.InvariantCulture);
}

public sealed record Question(string Text);

public sealed record Table(List<string> Columns, List<List<string>> Rows, string Locator = "");

public sealed record Policy(string Text = "", string Locator = "");

public sealed record Spend(string Category, double Total, Dictionary<string, double> ByMonth);

public sealed record Variance(
    string Category,
    double Actual,
    double Budget,
    double Pct,
    double Threshold,
    bool WithinPolicy);

public sealed record Answer(string Text, Dictionary<string, double> Figures, List<string> Citations);
