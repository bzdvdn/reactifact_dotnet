namespace Reactifact.Knowledge;

/// <summary>How per-document failures are handled during ingestion.</summary>
public enum DocumentErrorMode
{
    /// <summary>Abort the whole run on the first failed document.</summary>
    FailFast,
    /// <summary>Collect failures and keep processing other documents.</summary>
    Collect,
}
