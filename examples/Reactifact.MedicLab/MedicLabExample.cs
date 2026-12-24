using System.Globalization;
using System.Text.Json;

namespace Reactifact.MedicLabExample;

/// <summary>
/// Evidence-based hypothesis laboratory: a question spawns competing
/// hypotheses, each investigated over local fixture pages with deterministic
/// support/contradiction scoring, then ranked into an explicit uncertainty report.
/// </summary>
public static class MedicLabExample
{
    private static readonly (string Statement, (string Page, string Relation)[] Evidence)[] DemoHypotheses =
    [
        ("vitamin D supplementation prevents winter colds",
            [("pro_cohort", "supports"), ("pro_metaanalysis", "supports"), ("contra_rct", "contradicts"), ("contra_causation", "contradicts")]),
        ("vitamin D has no meaningful effect on colds",
            [("contra_rct", "supports"), ("contra_causation", "supports"), ("pro_metaanalysis", "contradicts")]),
        ("vitamin D helps only in vitamin-D-deficient individuals",
            [("pro_mechanism", "supports"), ("neutral_deficiency_only", "supports"), ("contra_rct", "contradicts")]),
        ("the evidence on vitamin D and colds is mixed and insufficient",
            [("neutral_limitations", "supports"), ("neutral_deficiency_only", "supports"), ("pro_metaanalysis", "contradicts")]),
    ];

    /// <summary>Builds the hypothesis investigation flow.</summary>
    public static Flow BuildFlow()
    {
        var flow = new Flow("medic-lab");
        var question = flow.Input<Question>();
        var generator = flow.Node<Hypothesis>(
            "generator",
            ctx =>
            {
                var q = ctx.Get<Question>("question");
                for (var index = 0; index < DemoHypotheses.Length; index++)
                {
                    var id = $"hyp:{q.Id}:{index}";
                    ctx.Changes.Create(new Hypothesis
                    {
                        QuestionId = q.Id,
                        Statement = DemoHypotheses[index].Statement,
                        Status = "open",
                    }, id);
                    ctx.Changes.Link(id, "answers", q.Id);
                }
                return NodeOutput<Hypothesis>.None;
            },
            Inputs.Of(("question", question)),
            provenance: null);

        var investigator = flow.Node<Hypothesis>(
            "investigator",
            ctx =>
            {
                var hypotheses = ctx.Context.List<Hypothesis>()
                    .Where(hyp => hyp.Data.Status == "open")
                    .ToArray();
                foreach (var hypArt in hypotheses)
                {
                    var spec = DemoHypotheses[ParseIndex(hypArt.Id) % DemoHypotheses.Length];
                    var supports = 0;
                    var contradicts = 0;
                    var coverage = 0;
                    var confidenceSum = 0.0;
                    for (var index = 0; index < spec.Evidence.Length; index++)
                    {
                        var (page, relation) = spec.Evidence[index];
                        var content = ReadPage(page);
                        var text = string.Join(" ", content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                        if (text.Length > 220)
                        {
                            text = text[..220];
                        }
                        var score = Math.Round(0.9 - (index * 0.1), 2);
                        var evidenceId = $"evidence:{hypArt.Id}:{index}";
                        ctx.Changes.Create(new Evidence(hypArt.Data.QuestionId, hypArt.Id, text, page + ".md", score), evidenceId);
                        ctx.Changes.Link(evidenceId, "extracted_from", hypArt.Id);
                        if (relation == "supports")
                        {
                            supports++;
                            ctx.Changes.Link(evidenceId, "supports", hypArt.Id);
                        }
                        else if (relation == "contradicts")
                        {
                            contradicts++;
                            ctx.Changes.Link(evidenceId, "contradicts", hypArt.Id);
                        }
                        coverage++;
                        var confidence = Math.Round(0.4 + (score * 0.5), 2);
                        confidenceSum += confidence;
                        var claimId = $"claim:{evidenceId}";
                        ctx.Changes.Create(new Claim(
                            hypArt.Data.QuestionId,
                            hypArt.Id,
                            text,
                            confidence,
                            confidence >= 0.6 ? "verified" : "weak"), claimId);
                        ctx.Changes.Link(claimId, "derived_from", evidenceId);
                    }
                    var confidenceAvg = coverage == 0 ? 0.0 : Math.Round(confidenceSum / coverage, 2);
                    var totalScore = Math.Round(
                        (1.0 * supports) - (1.2 * contradicts) + (0.3 * coverage) + (0.5 * confidenceAvg), 2);
                    var verdict = totalScore >= 0.35 ? "supported" : totalScore <= -0.35 ? "refuted" : "inconclusive";
                    ctx.Changes.Update(hypArt.Id, hypArt.Data with
                    {
                        Status = verdict,
                        Score = totalScore,
                        Supports = supports,
                        Contradicts = contradicts,
                        Coverage = coverage,
                        Confidence = confidenceAvg,
                    });
                }
                return NodeOutput<Hypothesis>.None;
            },
            Inputs.Of(("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status == "open").Debounce())),
            provenance: null);
        _ = investigator;

        var reporter = flow.Node<ResearchReport>(
            "reporter",
            ctx =>
            {
                var q = ctx.Get<Question>("question");
                var reportId = $"report:{q.Id}";
                if (ctx.Context.Get(reportId) is not null)
                {
                    return NodeOutput<ResearchReport>.None;
                }
                var hypotheses = ctx.Context.List<Hypothesis>()
                    .Where(hyp => hyp.Data.QuestionId == q.Id)
                    .ToArray();
                if (hypotheses.Length == 0 || hypotheses.Any(hyp => hyp.Data.Status == "open"))
                {
                    return NodeOutput<ResearchReport>.None;
                }
                var ranking = hypotheses.Select(hyp => new HypothesisRank(
                        hyp.Id,
                        hyp.Data.Statement,
                        hyp.Data.Score,
                        hyp.Data.Supports,
                        hyp.Data.Contradicts,
                        hyp.Data.Coverage,
                        hyp.Data.Confidence,
                        hyp.Data.Status))
                    .OrderByDescending(rank => rank.Score)
                    .ThenBy(rank => rank.Statement, StringComparer.Ordinal)
                    .ToArray();
                var top = ranking[0];
                var inconclusive = ranking.Count(rank => rank.Verdict == "inconclusive");
                var refuted = ranking.Count(rank => rank.Verdict == "refuted");
                var uncertainty = $"not all alternatives are closed; {inconclusive} inconclusive, {refuted} refuted";
                var report = new ResearchReport(
                    q.Id,
                    $"Most supported: «{top.Statement}» (score {top.Score.ToString("0.##", CultureInfo.InvariantCulture)}).",
                    uncertainty,
                    ranking);
                ctx.Changes.Create(report, reportId);
                foreach (var rank in ranking)
                {
                    ctx.Changes.Link(reportId, "supported_by", rank.HypothesisId);
                }
                return NodeOutput<ResearchReport>.None;
            },
            Inputs.Of(("question", question.Readonly()), ("hyp_art", flow.Watch<Hypothesis>().Where(hyp => hyp.Status != "open").Debounce())),
            provenance: null);

        flow.Output(reporter.Created);
        return flow;
    }

    /// <summary>Runs the deterministic CLI.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase) || args.Contains("-h", StringComparer.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("""
                Reactifact.MedicLab — evidence-based hypothesis laboratory

                Usage:
                  dotnet run --project examples/Reactifact.MedicLab -- [--question <text>] [--json]
                """).ConfigureAwait(false);
            return 0;
        }
        var question = ValueOf(args, "--question") ?? "Does vitamin D prevent winter colds?";
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var result = await BuildFlow().BuildApplication().RunAsync(new Question(question)).ConfigureAwait(false);
        var report = result.Context.Latest<ResearchReport>()?.Data;
        if (report is null)
        {
            await error.WriteLineAsync("No research report was produced.").ConfigureAwait(false);
            return 1;
        }
        if (json)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true }))
                .ConfigureAwait(false);
            return 0;
        }
        await output.WriteLineAsync($"question: {question}").ConfigureAwait(false);
        await output.WriteLineAsync($"answer: {report.Answer}").ConfigureAwait(false);
        await output.WriteLineAsync($"uncertainty: {report.Uncertainty}").ConfigureAwait(false);
        foreach (var rank in report.Ranking)
        {
            await output.WriteLineAsync(
                $"  - [{rank.Verdict}] {rank.Statement} (score {rank.Score.ToString("0.##", CultureInfo.InvariantCulture)}, {rank.Supports} for / {rank.Contradicts} against, coverage {rank.Coverage})")
                .ConfigureAwait(false);
        }
        return 0;
    }

    private static int ParseIndex(string id)
    {
        var index = id.LastIndexOf(':');
        return index >= 0 && int.TryParse(id[(index + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

    private static string ReadPage(string name)
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var path = Path.Combine(root, "pages", name + ".md");
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
            var examplePath = Path.Combine(root, "examples", "Reactifact.MedicLab", "pages", name + ".md");
            if (File.Exists(examplePath))
            {
                return File.ReadAllText(examplePath);
            }
        }
        return $"{name} fixture page";
    }

    private static string? ValueOf(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return index + 1 < args.Length ? args[index + 1] : null;
            }
            if (args[index].StartsWith(option + "=", StringComparison.Ordinal))
            {
                return args[index][(option.Length + 1)..];
            }
        }
        return null;
    }
}
