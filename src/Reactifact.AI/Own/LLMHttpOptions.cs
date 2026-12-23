namespace Reactifact.AI;

/// <summary>HTTP-level options shared by own-layer LLM/embedding providers.</summary>
public sealed class LLMHttpOptions
{
    /// <summary>Optional API key; overrides the key passed separately to a provider constructor.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Optional auth header name; provider default is used when null.</summary>
    public string? AuthHeader { get; init; }

    /// <summary>Optional auth scheme (for example <c>Bearer</c>); empty or <see cref="RawKey"/> means raw key.</summary>
    public string? AuthScheme { get; init; }

    /// <summary>When true, send the API key raw without an auth scheme.</summary>
    public bool RawKey { get; init; }

    /// <summary>Additional headers added to every provider request.</summary>
    public IReadOnlyDictionary<string, string> ExtraHeaders { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Additional top-level JSON fields merged into every request body.</summary>
    public IReadOnlyDictionary<string, object?> ExtraBody { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);
}
