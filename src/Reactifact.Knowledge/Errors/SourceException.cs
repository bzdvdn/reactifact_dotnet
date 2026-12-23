namespace Reactifact.Knowledge;

/// <summary>Raised when a connector or embedder source fails.</summary>
public sealed class SourceException : KnowledgeException
{
    /// <summary>Creates a source exception.</summary>
    public SourceException(string message) : base(message) { }
    /// <summary>Creates a source exception with an inner exception.</summary>
    public SourceException(string message, Exception inner) : base(message, inner) { }
}
