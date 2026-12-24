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
        var flow = new Flow("fintech-audit");
        var question = flow.Input<Question>();
        flow.Node<Table>(
            "materialize",
            async ctx =>
            {
                var q = ctx.Get<Question>("question");
                var docsSource = new FileSystemSource(data, "docs", extensions: [".md"]);
                var tablesSource = new CsvSource(data, "tables");
                var transactions = await ResolveCapturedAsync(
                    ctx, tablesSource, "transactions.csv", "doc:transactions.csv", q.Id).ConfigureAwait(false);
                var budget = await ResolveCapturedAsync(
                    ctx, tablesSource, "budget.csv", "doc:budget.csv", q.Id).ConfigureAwait(false);
                var policy = await ResolveCapturedAsync(
                    ctx, docsSource, "policy.md", "doc:policy.md", q.Id).ConfigureAwait(false);

                var transactionsTable = AssertTable(transactions.Content, "transactions.csv");
                var budgetTable = AssertTable(budget.Content, "budget.csv");
                ctx.Changes.Create(new Table(transactionsTable.Columns, transactionsTable.Rows, "transactions.csv"), "doc:transactions.csv");
                ctx.Changes.Create(new Table(budgetTable.Columns, budgetTable.Rows, "budget.csv"), "doc:budget.csv");
                ctx.Changes.Create(new Policy((string)policy.Content!, "policy.md"), "doc:policy.md");
                ctx.Changes.Link("doc:transactions.csv", Relations.DerivedFrom, q.Id);
                ctx.Changes.Link("doc:budget.csv", Relations.DerivedFrom, q.Id);
                ctx.Changes.Link("doc:policy.md", Relations.DerivedFrom, q.Id);
                ctx.Changes.Link("doc:transactions.csv", Relations.ExtractedFrom, "capture:doc:transactions.csv");
                ctx.Changes.Link("doc:budget.csv", Relations.ExtractedFrom, "capture:doc:budget.csv");
                ctx.Changes.Link("doc:policy.md", Relations.ExtractedFrom, "capture:doc:policy.md");
                return NodeOutput<Table>.None;
            },
            Inputs.Of(("question", question)),
            provenance: null);

        var spend = flow.Node<Spend>(
            "compute_spend",
            ctx =>
            {
                var table = ctx.Get<Table>("table");
                var q = ctx.Get<Question>("question");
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
                    id: $"spend:{q.Id}",
                    new ProvenanceLink(Relations.CalculatedFrom, table.Id),
                    new ProvenanceLink(Relations.DerivedFrom, q.Id));
            },
            Inputs.Of(("table", flow.Watch<Table>().Where(t => t.Locator == "transactions.csv")), ("question", question.Readonly())),
            provenance: null);

        var variance = flow.Node<Variance>(
            "compute_variance",
            ctx =>
            {
                var spendArt = ctx.Get<Spend>("spend");
                var q = ctx.Get<Question>("question");
                var budgetTable = ctx.Context.List<Table>().FirstOrDefault(t => t.Data.Locator == "budget.csv");
                if (budgetTable is null)
                {
                    return NodeOutput<Variance>.None;
                }
                double? budget = null;
                foreach (var row in budgetTable.Data.Rows)
                {
                    if (Cell(budgetTable.Data, row, "category") == spendArt.Data.Category)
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
                var actual = spendArt.Data.Total;
                var pct = budget.Value == 0 ? 0.0 : (actual - budget.Value) / budget.Value;
                return NodeOutput.Create(
                    new Variance(spendArt.Data.Category, actual, budget.Value, pct, Threshold, Math.Abs(pct) <= Threshold),
                    id: $"variance:{q.Id}",
                    new ProvenanceLink(Relations.CalculatedFrom, spendArt.Id),
                    new ProvenanceLink(Relations.CalculatedFrom, budgetTable.Id),
                    new ProvenanceLink(Relations.DerivedFrom, q.Id));
            },
            Inputs.Of(("spend", spend), ("question", question.Readonly())),
            provenance: null);

        var answer = flow.Node<AuditAnswer>(
            "answer",
            ctx =>
            {
                var varianceArt = ctx.Get<Variance>("variance");
                var q = ctx.Get<Question>("question");
                var v = varianceArt.Data;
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
                foreach (var rel in ctx.Context.Relations(sourceId: varianceArt.Id))
                {
                    if (rel.RelationName == Relations.CalculatedFrom && ctx.Context.Get(rel.TargetId) is { } target)
                    {
                        AddLocator(target);
                    }
                }
                foreach (var table in ctx.Context.List<Table>())
                {
                    AddLocator(table);
                }
                foreach (var policy in ctx.Context.List<Policy>())
                {
                    AddLocator(policy);
                }
                citations.Sort(StringComparer.Ordinal);
                var links = new List<ProvenanceLink> { new(Relations.SupportedBy, varianceArt.Id) };
                links.AddRange(ctx.Context.Related(varianceArt.Id, Relations.CalculatedFrom)
                    .Select(item => new ProvenanceLink(Relations.SupportedBy, item.Id)));
                links.AddRange(ctx.Context.List<Policy>().Select(policy => new ProvenanceLink(Relations.SupportedBy, policy.Id)));
                links.Add(new ProvenanceLink(Relations.DerivedFrom, q.Id));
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
                    id: $"auditanswer:{q.Id}",
                    links: [.. links]);
            },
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

    private static async Task<ResolvedSource> ResolveCapturedAsync(
        NodeContext ctx,
        ISource source,
        string locator,
        string docId,
        string questionId)
    {
        var reference = new SourceRef
        {
            SourceId = source.SourceId,
            Locator = locator,
            QueryId = questionId,
        };
        var resolution = await source.ResolveCapturedAsync(reference, ctx.CancellationToken).ConfigureAwait(false);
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
        ctx.Changes.Create(capture, captureId);
        ctx.Changes.Link(captureId, Relations.DerivedFrom, questionId);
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
