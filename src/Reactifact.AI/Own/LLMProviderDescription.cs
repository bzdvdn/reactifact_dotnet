namespace Reactifact.AI;

/// <summary>Credential-free description of an <see cref="LLMSpec"/> for logs and diagnostics.</summary>
public sealed record LLMProviderDescription
{
    /// <summary>Resolved provider name.</summary>
    public string Provider { get; init; } = "";

    /// <summary>Configured model id, when set.</summary>
    public string? Model { get; init; }

    /// <summary>Configured base URL, when set.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Whether a provider profile (provider, model or base URL) was supplied.</summary>
    public bool Configured { get; init; }

    /// <summary>Whether an API key is available from the spec or environment.</summary>
    public bool HasApiKey { get; init; }

    /// <summary>Environment variable explicitly named for the key, when set.</summary>
    public string? ApiKeyEnv { get; init; }

    /// <summary>Whether anonymous/local endpoints are allowed without a key.</summary>
    public bool AllowAnonymous { get; init; }

    /// <summary>Per-request timeout.</summary>
    public TimeSpan Timeout { get; init; }

    /// <summary>Maximum number of attempts per completion call.</summary>
    public int RetryAttempts { get; init; }

    /// <summary>Base delay between retries.</summary>
    public TimeSpan RetryBackoff { get; init; }

    /// <summary>Minimum interval between call starts.</summary>
    public TimeSpan MinInterval { get; init; }

    /// <summary>Maximum output tokens, when set.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>Sampling temperature, when set.</summary>
    public double? Temperature { get; init; }

    /// <summary>Whether streaming usage is requested.</summary>
    public bool StreamUsage { get; init; }
}
