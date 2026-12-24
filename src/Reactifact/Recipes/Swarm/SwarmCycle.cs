namespace Reactifact;

/// <summary>A handoff would revisit an agent while repeats are disallowed.</summary>
public sealed class SwarmCycle : SwarmError
{
    /// <summary>Creates a cycle error.</summary>
    public SwarmCycle(string message) : base(message)
    {
    }
}
