namespace Reactifact;

/// <summary>Raised when a retrieval report does not meet required metric thresholds.</summary>
public sealed class RetrievalAssertionException : Exception
{
    /// <summary>Creates an assertion exception.</summary>
    public RetrievalAssertionException(string message, RetrievalReport report) : base(message)
    {
        Report = report;
    }

    /// <summary>Report that failed the assertion.</summary>
    public RetrievalReport Report { get; }
}
