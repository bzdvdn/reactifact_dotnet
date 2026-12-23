namespace Reactifact.AI;

/// <summary>Provider error carrying HTTP status and retryability information.</summary>
/// <param name="message">Human-readable error message.</param>
/// <param name="statusCode">HTTP status code when the error came from a provider response.</param>
/// <param name="retryable">True when retrying the request may succeed (429/5xx/network).</param>
/// <param name="responseBody">Raw provider response body, when available.</param>
/// <param name="innerException">Optional underlying exception.</param>
public sealed class LLMProviderException(
    string message,
    int? statusCode = null,
    bool retryable = false,
    string? responseBody = null,
    Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>HTTP status code returned by the provider, when available.</summary>
    public int? StatusCode { get; } = statusCode;

    /// <summary>True when retrying the request may succeed.</summary>
    public bool Retryable { get; } = retryable;

    /// <summary>Raw provider response body, when available.</summary>
    public string? ResponseBody { get; } = responseBody;
}
