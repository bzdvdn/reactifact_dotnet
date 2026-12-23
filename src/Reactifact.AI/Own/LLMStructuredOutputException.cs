namespace Reactifact.AI;

/// <summary>Thrown when a structured LLM response cannot be parsed into the requested type.</summary>
public sealed class LLMStructuredOutputException : Exception
{
    /// <summary>Creates a structured-output exception.</summary>
    /// <param name="message">Failure description.</param>
    /// <param name="rawText">Raw model output that failed parsing.</param>
    /// <param name="innerException">Underlying JSON/serialization exception, when available.</param>
    public LLMStructuredOutputException(string message, string? rawText = null, Exception? innerException = null)
        : base(message, innerException)
    {
        RawText = rawText;
    }

    /// <summary>Raw model output that failed parsing, when available.</summary>
    public string? RawText { get; }
}
