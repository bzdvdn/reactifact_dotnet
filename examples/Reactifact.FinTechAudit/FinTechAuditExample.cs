using System.Globalization;
using System.Text.Json;

namespace Reactifact.FinTechAuditExample;

/// <summary>
/// Auditable, reproducible finance answer: deterministic spend/variance
/// arithmetic over materialized CSV tables, provenance links and portable
/// <see cref="Audit"/> receipts with code/model/prompt version markers.
/// </summary>
public static class FinTechAuditExample
{
    /// <summary>Default finance question.</summary>
    public const string QuestionText = "What is the Q2 cloud spend variance, and does policy require approval?";
    /// <summary>Variance threshold requiring CFO approval.</summary>
    public const double Threshold = 0.10;

    /// <summary>Builds the deterministic audit flow.</summary>
    public static Flow BuildFlow(string? dataDir = null)
    {
        var data = dataDir ?? FindDataDir();
        var steps = new FinTechAuditSteps(data);
        var flow = new Flow("fintech-audit");
        var question = flow.Input<Question>();
        flow.Node<Table>(
            "materialize",
            steps.Materialize,
            Inputs.Of(("question", question)),
            provenance: null);

        var spend = flow.Node<Spend>(
            "compute_spend",
            FinTechAuditSteps.ComputeSpend,
            Inputs.Of(("table", flow.Watch<Table>().Where(t => t.Locator == "transactions.csv")), ("question", question.Readonly())),
            provenance: null);

        var variance = flow.Node<Variance>(
            "compute_variance",
            FinTechAuditSteps.ComputeVariance,
            Inputs.Of(("spend", spend), ("question", question.Readonly())),
            provenance: null);

        var answer = flow.Node<AuditAnswer>(
            "answer",
            FinTechAuditSteps.BuildAnswer,
            Inputs.Of(("variance", variance), ("question", question.Readonly())),
            provenance: null);
        flow.Output(answer);
        return flow;
    }

    /// <summary>Runs one deterministic pipeline pass with a stable seed id.</summary>
    public static async Task<Context> RunPipelineAsync(string? dataDir = null)
    {
        var context = new Context();
        context.Create(new Question(QuestionText), id: "q2");
        await BuildFlow(dataDir).BuildApplication(new RunConfig { Budget = new Budget { MaxRuns = 50 } })
            .RunAsync(context).ConfigureAwait(false);
        return context;
    }

    /// <summary>Runs the auditable finance CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.FinTechAudit — auditable, reproducible finance answer

                Usage:
                  dotnet run --project examples/Reactifact.FinTechAudit -- [--brief] [--json]
                """).ConfigureAwait(false);
            return 0;
        }
        var brief = args.Contains("--brief", StringComparer.OrdinalIgnoreCase);
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var context = await RunPipelineAsync().ConfigureAwait(false);
        var spend = context.Latest<Spend>() ?? throw new InvalidOperationException("no Spend artifact");
        var variance = context.Latest<Variance>() ?? throw new InvalidOperationException("no Variance artifact");
        var answer = context.Latest<AuditAnswer>() ?? throw new InvalidOperationException("no AuditAnswer artifact");
        var report = Audit.BuildReport(context, answer, sessionId: "fintech-audit");
        var digest = Audit.ContextHash(context);
        var second = await RunPipelineAsync().ConfigureAwait(false);
        if (Audit.ContextHash(second) != digest)
        {
            await error.WriteLineAsync("[FAILED] the second run hashed differently").ConfigureAwait(false);
            return 1;
        }
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                answer = answer.Data,
                spend = spend.Data,
                variance = variance.Data,
                audit = report,
                reproducible = true,
            }, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true })).ConfigureAwait(false);
            return 0;
        }
        if (brief)
        {
            await output.WriteLineAsync("fintech_audit — no API key; the number is computed in plain C#").ConfigureAwait(false);
            await output.WriteLineAsync(
                $"  variance vs budget: {variance.Data.Pct.ToString("+0.0%;-0.0%", CultureInfo.InvariantCulture)}   " +
                $"(threshold {variance.Data.Threshold.ToString("0%", CultureInfo.InvariantCulture)}, within policy: {variance.Data.WithinPolicy})").ConfigureAwait(false);
            await output.WriteLineAsync($"  answer:   {answer.Data.Text}").ConfigureAwait(false);
            await output.WriteLineAsync($"  sources:  {string.Join(", ", answer.Data.Citations)}").ConfigureAwait(false);
            await output.WriteLineAsync($"  context:  {digest}").ConfigureAwait(false);
            await output.WriteLineAsync(">>> re-running the pipeline… same hash — reproducible.").ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync("computed figures (plain C# — not the model):").ConfigureAwait(false);
        await output.WriteLineAsync(
            $"  cloud spend: ${spend.Data.Total.ToString("N0", CultureInfo.InvariantCulture)}  by month: " +
            string.Join(", ", spend.Data.ByMonth.Select(pair => $"{pair.Key}={pair.Value.ToString("0", CultureInfo.InvariantCulture)}"))).ConfigureAwait(false);
        await output.WriteLineAsync(
            $"  variance vs budget: {variance.Data.Pct.ToString("+0.0%;-0.0%", CultureInfo.InvariantCulture)} " +
            $"(threshold {variance.Data.Threshold.ToString("0%", CultureInfo.InvariantCulture)}, within policy: {variance.Data.WithinPolicy})").ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync($"answer: {answer.Data.Text}").ConfigureAwait(false);
        await output.WriteLineAsync($"citations: {string.Join(", ", answer.Data.Citations)}").ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteAsync(Audit.ReportToMarkdown(report)).ConfigureAwait(false);
        await output.WriteLineAsync($"context sha256: {digest}").ConfigureAwait(false);
        await output.WriteLineAsync(">>> re-running the same pipeline to prove reproducibility…").ConfigureAwait(false);
        await output.WriteLineAsync("[confirmed] the second run hashes identically — the answer is reproducible from its sources.").ConfigureAwait(false);
        return 0;
    }

    private static string FindDataDir()
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var direct = Path.Combine(root, "data");
            if (File.Exists(Path.Combine(direct, "transactions.csv")))
            {
                return direct;
            }
            var example = Path.Combine(root, "examples", "Reactifact.FinTechAudit", "data");
            if (File.Exists(Path.Combine(example, "transactions.csv")))
            {
                return example;
            }
        }
        throw new DirectoryNotFoundException("fintech_audit data directory not found");
    }
}
