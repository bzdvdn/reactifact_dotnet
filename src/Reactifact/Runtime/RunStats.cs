namespace Reactifact;

/// <summary>Internal immutable stats of one turn.</summary>
internal sealed class RunStats
{
    public int Runs { get; init; }
    public int Iterations { get; init; }
    public int Errors { get; init; }
    public RunOutcome Outcome { get; init; }
    public TimeSpan Duration { get; init; }
    public long PromptTokens { get; init; }
    public long CompletionTokens { get; init; }
    public double Cost { get; init; }
    public RunTrace? Trace { get; set; }
}
