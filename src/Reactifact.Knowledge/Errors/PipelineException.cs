namespace Reactifact.Knowledge;

/// <summary>Raised when an ingestion pipeline stage fails.</summary>
public sealed class PipelineException : KnowledgeException
{
    /// <summary>Creates a pipeline exception.</summary>
    public PipelineException(string message) : base(message) { }
    /// <summary>Creates a pipeline exception with an inner exception.</summary>
    public PipelineException(string message, Exception inner) : base(message, inner) { }
}
