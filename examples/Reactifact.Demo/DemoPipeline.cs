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
            DemoSteps.ComputeSpend,
            inputs: new Dictionary<string, Port>
            {
                ["table"] = tables.Where(table => table.Locator == "transactions.csv"),
                ["question"] = question.Readonly(),
            },
            provenance: null);

        var variancePort = flow.Node<Variance>(
            "compute_variance",
            DemoSteps.ComputeVariance,
            inputs: new Dictionary<string, Port>
            {
                ["spend"] = spendPort,
                ["question"] = question.Readonly(),
                ["tables"] = tables.Many().Readonly(),
            },
            provenance: null);

        var answerPort = flow.Node<Answer>(
            "answer",
            DemoSteps.Answer,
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
