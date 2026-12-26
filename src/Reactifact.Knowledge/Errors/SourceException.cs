namespace Reactifact.Knowledge;

/// <summary>Raised when an external knowledge source or remote service call fails.</summary>
public sealed class SourceException : KnowledgeException
{
    /// <summary>Creates a source exception.</summary>
    public SourceException(string message) : base(message) { }

    /// <summary>Creates a source exception with an inner exception.</summary>
    public SourceException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Creates a source exception carrying an HTTP status code.</summary>
    public SourceException(string message, int statusCode) : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>Creates a source exception with an inner exception and optional HTTP status code.</summary>
    public SourceException(string message, Exception inner, int? statusCode) : base(message, inner)
    {
        StatusCode = statusCode;
    }

    /// <summary>HTTP status code returned by the remote service, when applicable.</summary>
    public int? StatusCode { get; }
}
