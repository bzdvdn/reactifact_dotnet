using System.Globalization;
using System.Text.RegularExpressions;

namespace Reactifact.MedicLabExample;

/// <summary>Typed steps for the hypothesis laboratory, including optional HITL steering.</summary>
internal static partial class MedicLabSteps
{
    /// <summary>Maximum number of interactive deepening rounds.</summary>
    public const int MaxDepth = 2;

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
    public static NodeOutput<Hypothesis> Generator(
        Artifact<Question> question,
        IReadOnlyContext context,
        Changes changes)
    {
        if (context.List<Hypothesis>().Any(hypothesis => hypothesis.Data.QuestionId == question.Id))
        {
            return NodeOutput<Hypothesis>.None;
        }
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
            .OrderBy(hyp => hyp.Id, StringComparer.Ordinal)
            .ToArray();
        foreach (var hypArt in hypotheses)
        {
            var spec = DemoHypotheses[ParseIndex(hypArt.Id) % DemoHypotheses.Length];
            var round = Math.Max(0, hypArt.Data.Round);
            var existingEvidence = context.List<Evidence>()
                .Where(evidence => evidence.Data.HypothesisId == hypArt.Id)
                .ToArray();
            var existingClaims = context.List<Claim>()
                .Where(claim => claim.Data.HypothesisId == hypArt.Id)
                .ToArray();
            var sources = existingEvidence
                .Select(evidence => evidence.Data.Source)
                .ToHashSet(StringComparer.Ordinal);
            var supports = context.Relations(targetId: hypArt.Id, relation: "supports").Count();
            var contradicts = context.Relations(targetId: hypArt.Id, relation: "contradicts").Count();
            var confidenceSum = existingClaims.Sum(claim => claim.Data.Confidence);
            var claimCount = existingClaims.Length;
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
                var evidenceId = round == 0
                    ? $"evidence:{hypArt.Id}:{index}"
                    : $"evidence:{hypArt.Id}:r{round}:{index}";
                if (context.Get(evidenceId) is not null)
                {
                    continue;
                }
                changes.Create(new Evidence(
                    hypArt.Data.QuestionId,
                    hypArt.Id,
                    text,
                    page + ".md",
                    score,
                    round), evidenceId);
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
                sources.Add(page + ".md");
                var confidence = Math.Round(0.4 + (score * 0.5), 2);
                confidenceSum += confidence;
                claimCount++;
                var claimId = $"claim:{evidenceId}";
                changes.Create(new Claim(
                    hypArt.Data.QuestionId,
                    hypArt.Id,
                    text,
                    confidence,
                    confidence >= 0.6 ? "verified" : "weak"), claimId);
                changes.Link(claimId, "derived_from", evidenceId);
            }
            var coverage = sources.Count;
            var confidenceAvg = claimCount == 0 ? 0.0 : Math.Round(confidenceSum / claimCount, 2);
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
    public static NodeOutput<Hypothesis> Steer(
        Artifact<Question> question,
        IReadOnlyContext context,
        Human<Hypothesis> human,
        Changes changes)
    {
        if (context.List<ResearchReport>().Any(report => report.Data.QuestionId == question.Id) ||
            context.HasPendingQuestion())
        {
            return NodeOutput<Hypothesis>.None;
        }
        var hypotheses = context.List<Hypothesis>()
            .Where(hyp => hyp.Data.QuestionId == question.Id)
            .OrderBy(hyp => ParseIndex(hyp.Id))
            .ToArray();
        if (hypotheses.Length == 0 || hypotheses.Any(hyp => hyp.Data.Status == "open"))
        {
            return NodeOutput<Hypothesis>.None;
        }
        if (question.Data.Depth >= MaxDepth)
        {
            var requestId = $"report-request:{question.Id}";
            if (context.Get(requestId) is null)
            {
                changes.Create(new ReportRequest(question.Id), requestId);
            }
            return NodeOutput<Hypothesis>.None;
        }
        return human.Ask<SteerDecision>(
            BuildSteerQuestion(hypotheses),
            QuestionKind.General,
            notes: new Dictionary<string, object?> { ["question_id"] = question.Id },
            id: $"steer:{question.Id}:{question.Data.Depth}");
    }

    [Node]
    public static NodeOutput<Hypothesis> ApplySteer(
        Artifact<SteerDecision> answer,
        Artifact<Question> question,
        IReadOnlyContext context,
        Changes changes)
    {
        var raw = (answer.Data.Answer ?? "").Trim();
        if (IsStop(raw))
        {
            var requestId = $"report-request:{question.Id}";
            if (context.Get(requestId) is null)
            {
                changes.Create(new ReportRequest(question.Id), requestId);
            }
            return NodeOutput<Hypothesis>.None;
        }
        var match = SteerIndexRegex().Match(raw);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            return NodeOutput<Hypothesis>.None;
        }
        var hypotheses = context.List<Hypothesis>()
            .Where(hyp => hyp.Data.QuestionId == question.Id)
            .OrderBy(hyp => ParseIndex(hyp.Id))
            .ToArray();
        if (index < 0 || index >= hypotheses.Length)
        {
            return NodeOutput<Hypothesis>.None;
        }
        var target = hypotheses[index];
        if (target.Data.Status == "open")
        {
            return NodeOutput<Hypothesis>.None;
        }
        changes.Update(target.Id, target.Data with
        {
            Status = "open",
            Round = Math.Max(0, target.Data.Round) + 1,
        });
        changes.Update(question.Id, question.Data with { Depth = question.Data.Depth + 1 });
        return NodeOutput<Hypothesis>.None;
    }

    [Node]
    public static NodeOutput<ResearchReport> Reporter(
        Artifact<Question> question,
        IReadOnlyContext context,
        Changes changes) =>
        BuildReport(question, context, changes);

    [Node]
    public static NodeOutput<ResearchReport> ReporterInteractive(
        Artifact<ReportRequest> signal,
        Artifact<Question> question,
        IReadOnlyContext context,
        Changes changes) =>
        BuildReport(question, context, changes);

    /// <summary>True when a free-text steering reply asks for the final report.</summary>
    public static bool IsStop(string answer)
    {
        var normalized = (answer ?? "").Trim().ToLowerInvariant();
        return normalized.StartsWith("stop", StringComparison.Ordinal) ||
               normalized is "no" or "done" or "хватит" or "стоп";
    }

    /// <summary>True when a reply is a valid steering command (stop or hypothesis index).</summary>
    public static bool IsSteerReply(string answer)
    {
        var normalized = (answer ?? "").Trim();
        return IsStop(normalized) || SteerIndexRegex().IsMatch(normalized);
    }

    private static NodeOutput<ResearchReport> BuildReport(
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

    private static string BuildSteerQuestion(IReadOnlyList<Artifact<Hypothesis>> hypotheses)
    {
        var lines = hypotheses.Select((hyp, index) =>
            $"  [{index}] {hyp.Data.Status}, score {hyp.Data.Score.ToString("0.##", CultureInfo.InvariantCulture)} " +
            $"({hyp.Data.Supports} for / {hyp.Data.Contradicts} against)\n" +
            $"       «{hyp.Data.Statement}»");
        return "All hypotheses have been evaluated. Deepen one, or stop for the final report?\n\n" +
               string.Join("\n", lines) +
               "\n\nReply with a number (0-3) to deepen that hypothesis, or «stop» for the report.";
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

    [GeneratedRegex(@"^[hH]?(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SteerIndexRegex();
}
