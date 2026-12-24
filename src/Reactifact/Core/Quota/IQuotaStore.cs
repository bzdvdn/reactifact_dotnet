namespace Reactifact;

/// <summary>Minimal persistence for quota windows (in-memory by default, shared store for a fleet).</summary>
public interface IQuotaStore
{
    /// <summary>Returns the stored window for a key, or null.</summary>
    QuotaWindow? Get(string key);
    /// <summary>Stores or replaces the window for a key.</summary>
    void Set(string key, QuotaWindow window);
}
