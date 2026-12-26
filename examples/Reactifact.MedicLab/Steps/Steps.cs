using System.Globalization;

namespace Reactifact.MedicLabExample;

/// <summary>Typed steps for the hypothesis laboratory.</summary>
internal static class MedicLabSteps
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

    [Node]
    public static NodeOutput<Hypothesis> Generator(Artifact<Question> question, Changes changes)
    {
        for (var index = 0; index < DemoHypotheses.Length; index++)
        {
            var id = $"hyp:{question.Id}:{index}";
            changes.Create(new Hypothesis
            {
                QuestionId = question.Id,
                Statement = DemoHypotheses[index].Statement,
                Status = "open",
            }, id);
            changes.Link(id, "answers", question.Id);
        }
        return NodeOutput<Hypothesis>.None;
    }

    [Node]
    public static NodeOutput<Hypothesis> Investigator(IReadOnlyContext context, Changes changes)
    {
        var hypotheses = context.List<Hypothesis>()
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
                changes.Create(new Evidence(hypArt.Data.QuestionId, hypArt.Id, text, page + ".md", score), evidenceId);
                changes.Link(evidenceId, "extracted_from", hypArt.Id);
                if (relation == "supports")
                {
                    supports++;
                    changes.Link(evidenceId, "supports", hypArt.Id);
                }
                else if (relation == "contradicts")
                {
                    contradicts++;
                    changes.Link(evidenceId, "contradicts", hypArt.Id);
                }
                coverage++;
                var confidence = Math.Round(0.4 + (score * 0.5), 2);
                confidenceSum += confidence;
                var claimId = $"claim:{evidenceId}";
                changes.Create(new Claim(
                    hypArt.Data.QuestionId,
                    hypArt.Id,
                    text,
                    confidence,
                    confidence >= 0.6 ? "verified" : "weak"), claimId);
                changes.Link(claimId, "derived_from", evidenceId);
            }
            var confidenceAvg = coverage == 0 ? 0.0 : Math.Round(confidenceSum / coverage, 2);
            var totalScore = Math.Round(
                (1.0 * supports) - (1.2 * contradicts) + (0.3 * coverage) + (0.5 * confidenceAvg), 2);
            var verdict = totalScore >= 0.35 ? "supported" : totalScore <= -0.35 ? "refuted" : "inconclusive";
            changes.Update(hypArt.Id, hypArt.Data with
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
    }

    [Node]
    public static NodeOutput<ResearchReport> Reporter(
        Artifact<Question> question,
        IReadOnlyContext context,
        Changes changes)
    {
        var reportId = $"report:{question.Id}";
        if (context.Get(reportId) is not null)
        {
            return NodeOutput<ResearchReport>.None;
        }
        var hypotheses = context.List<Hypothesis>()
            .Where(hyp => hyp.Data.QuestionId == question.Id)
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
            question.Id,
            $"Most supported: «{top.Statement}» (score {top.Score.ToString("0.##", CultureInfo.InvariantCulture)}).",
            uncertainty,
            ranking);
        changes.Create(report, reportId);
        foreach (var rank in ranking)
        {
            changes.Link(reportId, "supported_by", rank.HypothesisId);
        }
        return NodeOutput<ResearchReport>.None;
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
}
