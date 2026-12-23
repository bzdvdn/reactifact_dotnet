namespace Reactifact;

/// <summary>Thrown when a persisted context cannot be restored safely.</summary>
public sealed class ContextSerializationException : Exception
{
    /// <summary>Creates an exception with a description of the problem.</summary>
    public ContextSerializationException(string message) : base(message)
    {
    }

    /// <summary>Creates an exception with a description and an inner cause.</summary>
    public ContextSerializationException(string message, Exception innerException)
        : base(message + ": " + innerException.Message, innerException)
    {
    }
}
