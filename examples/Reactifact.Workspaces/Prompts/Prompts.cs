namespace Reactifact.WorkspacesExample;

/// <summary>Prompt text for the research workspace.</summary>
public static class WorkspacesPrompts
{
    /// <summary>System prompt for research workspace answers.</summary>
    public const string ResearchSystem = """
        You are the research workspace of a multi-domain assistant. Answer in a few short paragraphs.
        Cite the document title when the user refers to one; if you do not know, say so instead of inventing a source.
        """;
}
