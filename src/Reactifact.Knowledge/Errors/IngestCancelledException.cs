namespace Reactifact.Knowledge;

/// <summary>Raised when an ingestion run is cooperatively cancelled.</summary>
public sealed class IngestCancelledException : KnowledgeException
{
    /// <summary>Creates a cancellation exception.</summary>
    public IngestCancelledException() : base("knowledge ingestion was cancelled") { }
}
