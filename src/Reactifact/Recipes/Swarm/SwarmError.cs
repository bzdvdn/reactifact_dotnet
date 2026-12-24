namespace Reactifact;

/// <summary>Base error for a broken swarm handoff chain.</summary>
public class SwarmError : Exception
{
    /// <summary>Creates a swarm error with a message.</summary>
    public SwarmError(string message) : base(message)
    {
    }

    /// <summary>Creates a swarm error with a message and inner exception.</summary>
    public SwarmError(string message, Exception innerException) : base(message, innerException)
    {
    }
}
