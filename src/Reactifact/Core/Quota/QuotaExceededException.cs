namespace Reactifact;

/// <summary>Describes the limit exhausted by a quota key.</summary>
public sealed class QuotaExceededException : Exception
{
    /// <summary>Creates a quota exception.</summary>
    /// <param name="key">Quota key (for example principal id).</param>
    /// <param name="limit">Exhausted limit name: <c>max_tokens</c>, <c>max_cost</c> or <c>max_calls</c>.</param>
    /// <param name="usage">Usage at the time the limit was observed.</param>
    public QuotaExceededException(string key, string limit, QuotaUsage usage)
        : base($"quota {limit} exceeded for '{key}'")
    {
        Key = key;
        Limit = limit;
        Usage = usage;
    }

    /// <summary>Quota key.</summary>
    public string Key { get; }
    /// <summary>Exhausted limit name.</summary>
    public string Limit { get; }
    /// <summary>Usage snapshot at the observation time.</summary>
    public QuotaUsage Usage { get; }
}
