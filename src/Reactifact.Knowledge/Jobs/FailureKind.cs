namespace Reactifact.Knowledge;

/// <summary>Whether a queue should retry a failed ingest.</summary>
public enum FailureKind
{
    /// <summary>Retryable failure (source/network/timeout).</summary>
    Transient,
    /// <summary>Non-retryable failure (configuration or data error).</summary>
    Permanent,
}

/// <summary>Failure classification helpers for queue retry policies.</summary>
public static class JobFailureClassifier
{
    /// <summary>Classifies an ingest exception as transient or permanent.</summary>
    public static FailureKind Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is SourceException or TimeoutException or HttpRequestException or IOException
            ? FailureKind.Transient
            : FailureKind.Permanent;
    }

    /// <summary>Lowercase wire value of a failure kind.</summary>
    public static string ToWireValue(this FailureKind kind) =>
        kind == FailureKind.Transient ? "transient" : "permanent";
}
