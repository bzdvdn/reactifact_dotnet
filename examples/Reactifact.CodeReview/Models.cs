namespace Reactifact.CodeReviewExample;

/// <summary>Input diff and optional extra review guidance.</summary>
public sealed record ReviewRequest(string Diff, string Instructions = "");

/// <summary>One file parsed from a unified diff.</summary>
public sealed record ChangedFile(string RequestId, string Path, string Patch);

/// <summary>One concrete review finding.</summary>
public sealed record Finding
{
    /// <summary>File path.</summary>
    public string File { get; init; } = "";
    /// <summary>Line number in the new file, when known.</summary>
    public int? Line { get; init; }
    /// <summary>Severity: info, warning or error.</summary>
    public string Severity { get; init; } = "warning";
    /// <summary>Stable rule id.</summary>
    public string Rule { get; init; } = "";
    /// <summary>Human-readable actionable message.</summary>
    public string Message { get; init; } = "";
}

/// <summary>Structured LLM response for one file.</summary>
public sealed record ReviewBody
{
    /// <summary>Findings proposed by the model.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}

/// <summary>Aggregated findings for one changed file.</summary>
public sealed record FileReview(string RequestId, string Path, IReadOnlyList<Finding> Findings);

/// <summary>Final review report artifact.</summary>
public sealed record ReviewReport(string RequestId, int FileCount, int FindingCount, string Text);
