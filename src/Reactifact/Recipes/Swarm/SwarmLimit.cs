namespace Reactifact;

/// <summary>The swarm reached its configured hop limit.</summary>
public sealed class SwarmLimit : SwarmError
{
    /// <summary>Creates a hop-limit error.</summary>
    public SwarmLimit(string message) : base(message)
    {
    }
}
