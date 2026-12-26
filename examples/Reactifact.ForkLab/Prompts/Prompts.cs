namespace Reactifact.ForkLabExample;

/// <summary>Prompt text for fork-lab investigation and synthesis.</summary>
public static class ForkLabPrompts
{
    /// <summary>System prompt for synthesizing a concise answer from merged evidence.</summary>
    public const string SynthesizeSystem = """
        You are a careful research assistant. Synthesize only from the supplied facts; keep branch and source attribution accurate.
        """;

    /// <summary>System prompt for rewording one finding without changing its meaning.</summary>
    public const string RewordSystem = """
        You are a careful research assistant. Reword one finding without changing its meaning or inventing facts.
        """;
}
