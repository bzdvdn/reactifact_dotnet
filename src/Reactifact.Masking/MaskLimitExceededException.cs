namespace Reactifact.Masking;

/// <summary>Thrown when a configured masking limit is exceeded; partial masking is never sent.</summary>
/// <param name="what">Limit subject, for example <c>placeholders</c> or <c>terms</c>.</param>
/// <param name="limit">Configured limit.</param>
public sealed class MaskLimitExceededException(string what, int limit)
    : MaskingException($"masking limit exceeded: {what} > {limit}")
{
    /// <summary>Limit subject.</summary>
    public string What { get; } = what;

    /// <summary>Configured limit.</summary>
    public int Limit { get; } = limit;
}
