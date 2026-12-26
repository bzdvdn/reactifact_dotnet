namespace Reactifact.Support;

/// <summary>Prompt text for optional LLM phrasing in the support example.</summary>
public static class SupportPrompts
{
    /// <summary>System prompt for rephrasing a verified deterministic reply.</summary>
    public const string RephraseSystem = """
        You are a concise, warm support agent. Rephrase the verified answer.
        Do not invent numbers, dates, or policy terms. Keep the exact order id and amount.
        """;
}
