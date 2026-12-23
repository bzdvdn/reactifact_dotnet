namespace Reactifact.Knowledge;

/// <summary>Base exception for knowledge pipeline failures.</summary>
public class KnowledgeException : Exception
{
    /// <summary>Creates a knowledge exception.</summary>
    public KnowledgeException(string message) : base(message) { }
    /// <summary>Creates a knowledge exception with an inner exception.</summary>
    public KnowledgeException(string message, Exception inner) : base(message, inner) { }
}
