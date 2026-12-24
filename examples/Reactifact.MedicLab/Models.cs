namespace Reactifact.MedicLabExample;

/// <summary>Research question processed by the hypothesis laboratory.</summary>
public sealed record Question(string Text);

/// <summary>Candidate answer with lifecycle status and accumulated scores.</summary>
public sealed record Hypothesis
{
    /// <summary>Owning question id.</summary>
    public string QuestionId { get; init; } = "";
    /// <summary>Candidate statement.</summary>
    public string Statement { get; init; } = "";
    /// <summary>open → supported | refuted | inconclusive.</summary>
    public string Status { get; init; } = "open";
    /// <summary>Deterministic score.</summary>
    public double Score { get; init; }
    /// <summary>Support count.</summary>
    public int Supports { get; init; }
    /// <summary>Contradiction count.</summary>
    public int Contradicts { get; init; }
    /// <summary>Distinct pages considered.</summary>
    public int Coverage { get; init; }
    /// <summary>Average claim confidence.</summary>
    public double Confidence { get; init; }
}

/// <summary>One page finding tagged to a hypothesis.</summary>
public sealed record Evidence(string QuestionId, string HypothesisId, string Text, string Source, double Score);

/// <summary>Extracted claim with confidence status.</summary>
public sealed record Claim(string QuestionId, string HypothesisId, string Text, double Confidence, string Status);

/// <summary>Ranked hypothesis row in the final report.</summary>
public sealed record HypothesisRank(string HypothesisId, string Statement, double Score, int Supports, int Contradicts, int Coverage, double Confidence, string Verdict);

/// <summary>Final uncertain-evidence report.</summary>
public sealed record ResearchReport(string QuestionId, string Answer, string Uncertainty, IReadOnlyList<HypothesisRank> Ranking);
