namespace Reactifact.CodeReviewExample;

/// <summary>Prompt text for the optional LLM code review pass.</summary>
public static class CodeReviewPrompts
{
    /// <summary>System prompt for reviewing added lines in a unified diff.</summary>
    public const string ReviewSystem = """
        You are a careful code reviewer. Review only the added lines in the provided unified diff.
        Report concrete, actionable findings; do not invent issues. Prefer severity=error for security/data-loss bugs,
        warning for likely defects, info for maintainability notes.
        """;
}
