namespace Reactifact.AI;

/// <summary>
/// Declarative embedding-provider specification: one immutable value that
/// builds an <see cref="IEmbedder"/> or returns <c>null</c> with a reported
/// reason, mirroring the Python <c>EmbeddingSpec</c>.
/// </summary>
public sealed record EmbeddingSpec
{
    private static readonly string[] EnvironmentFields =
    [
        "provider", "model", "model_name", "base_url", "api_key", "api_key_env",
        "timeout", "timeout_seconds", "retry_attempts", "retry_backoff", "min_interval",
        "auth_header", "auth_scheme", "raw_key", "allow_anonymous",
    ];

    /// <summary>Provider name: openai, openrouter, mistral, together, fireworks, qwen, nvidia, compatible.</summary>
    public string? Provider { get; init; }

    /// <summary>Model id; provider default is used when null.</summary>
    public string? Model { get; init; }

    /// <summary>Base URL; provider default is used when null.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Explicit API key (not included in <see cref="Describe"/>).</summary>
    public string? ApiKey { get; init; }

    /// <summary>Environment variable name holding the API key.</summary>
    public string? ApiKeyEnv { get; init; }

    /// <summary>Per-call timeout (default 60 seconds; zero or infinite disables it).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Maximum attempts per embedding call (default 3).</summary>
    public int RetryAttempts { get; init; } = 3;

    /// <summary>Base delay before the first retry; grows exponentially (default 0.5 seconds).</summary>
    public TimeSpan RetryBackoff { get; init; } = TimeSpan.FromSeconds(0.5);

    /// <summary>Minimum interval between call starts; zero disables pacing.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.Zero;

    /// <summary>Override auth header name; provider default used when null.</summary>
    public string? AuthHeader { get; init; }

    /// <summary>Override auth scheme; provider default used when null.</summary>
    public string? AuthScheme { get; init; }

    /// <summary>Send the API key raw without an auth scheme.</summary>
    public bool RawKey { get; init; }

    /// <summary>Allow local/self-hosted endpoints without an API key.</summary>
    public bool AllowAnonymous { get; init; }

    /// <summary>Whether a provider profile (provider, model or base URL) was supplied.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Provider) ||
        !string.IsNullOrWhiteSpace(Model) ||
        !string.IsNullOrWhiteSpace(BaseUrl);

    /// <summary>Reads a spec from settings keys, optionally prefixed.</summary>
    public static EmbeddingSpec? FromMapping(IReadOnlyDictionary<string, object?> values, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(values);
        var normalized = ProviderMapping.Normalize(values);
        var provider = ProviderMapping.GetString(normalized, prefix, "provider");
        var model = ProviderMapping.GetString(normalized, prefix, "model") ??
                    ProviderMapping.GetString(normalized, prefix, "model_name");
        var baseUrl = ProviderMapping.GetString(normalized, prefix, "base_url");
        var apiKey = ProviderMapping.GetString(normalized, prefix, "api_key") ??
                     ProviderMapping.GetString(normalized, prefix, "api_token");
        var apiKeyEnv = ProviderMapping.GetString(normalized, prefix, "api_key_env") ??
                        ProviderMapping.GetString(normalized, prefix, "api_token_env");
        if (string.IsNullOrWhiteSpace(provider) &&
            string.IsNullOrWhiteSpace(model) &&
            string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }
        var timeout = ProviderMapping.GetDouble(normalized, prefix, "timeout") ??
                      ProviderMapping.GetDouble(normalized, prefix, "timeout_seconds") ??
                      60;
        var retryBackoff = ProviderMapping.GetDouble(normalized, prefix, "retry_backoff") ?? 0.5;
        var minInterval = ProviderMapping.GetDouble(normalized, prefix, "min_interval") ?? 0;
        return new EmbeddingSpec
        {
            Provider = provider,
            Model = model,
            BaseUrl = baseUrl,
            ApiKey = apiKey,
            ApiKeyEnv = apiKeyEnv,
            Timeout = TimeSpan.FromSeconds(timeout),
            RetryAttempts = ProviderMapping.GetInt(normalized, prefix, "retry_attempts") ?? 3,
            RetryBackoff = TimeSpan.FromSeconds(retryBackoff),
            MinInterval = TimeSpan.FromSeconds(minInterval),
            AuthHeader = ProviderMapping.GetString(normalized, prefix, "auth_header"),
            AuthScheme = ProviderMapping.GetString(normalized, prefix, "auth_scheme"),
            RawKey = ProviderMapping.GetBool(normalized, prefix, "raw_key") ?? false,
            AllowAnonymous = ProviderMapping.GetBool(normalized, prefix, "allow_anonymous") ?? false,
        };
    }

    /// <summary>Reads a spec from prefixed environment variables (default prefix <c>REACTIFACT_EMBEDDING_</c>).</summary>
    public static EmbeddingSpec? FromEnvironment(
        string prefix = "REACTIFACT_EMBEDDING_",
        Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var values = ProviderMapping.FromEnvironment(prefix, getEnv, EnvironmentFields);
        return values.Count == 0 ? null : FromMapping(values, prefix);
    }

    /// <summary>
    /// Builds a spec from <c>OPENROUTER_API_KEY</c>/<c>OPENAI_API_KEY</c>/<c>AI_API_KEY</c>
    /// environment variables for convenient demo configuration.
    /// </summary>
    public static EmbeddingSpec? DetectEnvironment(Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var openRouterKey = getEnv("OPENROUTER_API_KEY");
        if (!string.IsNullOrWhiteSpace(openRouterKey))
        {
            return new EmbeddingSpec
            {
                Provider = "openrouter",
                Model = getEnv("OPENROUTER_EMBEDDING_MODEL"),
                BaseUrl = getEnv("OPENROUTER_BASE_URL"),
                ApiKey = openRouterKey,
            };
        }
        var openAiKey = getEnv("OPENAI_API_KEY");
        var openAiBase = getEnv("OPENAI_BASE_URL");
        if (!string.IsNullOrWhiteSpace(openAiKey) || !string.IsNullOrWhiteSpace(openAiBase))
        {
            return new EmbeddingSpec
            {
                Provider = "openai",
                Model = getEnv("OPENAI_EMBEDDING_MODEL"),
                BaseUrl = openAiBase,
                ApiKey = openAiKey,
            };
        }
        var aiKey = getEnv("AI_API_KEY");
        var aiBase = getEnv("AI_BASE_URL");
        var aiModel = getEnv("AI_EMBEDDING_MODEL");
        if (!string.IsNullOrWhiteSpace(aiKey) || !string.IsNullOrWhiteSpace(aiBase) || !string.IsNullOrWhiteSpace(aiModel))
        {
            return new EmbeddingSpec
            {
                Provider = "openai-compatible",
                Model = aiModel,
                BaseUrl = aiBase ?? "https://api.openai.com/v1",
                ApiKey = aiKey,
                AllowAnonymous = string.IsNullOrWhiteSpace(aiKey),
            };
        }
        return null;
    }

    /// <summary>Returns a credential-free description for logs and diagnostics.</summary>
    public EmbeddingProviderDescription Describe(Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        return new EmbeddingProviderDescription
        {
            Provider = ResolveProviderName(),
            Model = Model,
            BaseUrl = BaseUrl,
            Configured = IsConfigured,
            HasApiKey = ResolveKey(getEnv) is not null,
            ApiKeyEnv = ApiKeyEnv,
            AllowAnonymous = AllowAnonymous,
            Timeout = Timeout,
            RetryAttempts = RetryAttempts,
            RetryBackoff = RetryBackoff,
            MinInterval = MinInterval,
        };
    }

    /// <summary>Builds the embedder, or returns <c>null</c> and reports the reason.</summary>
    public IEmbedder? Build(
        HttpClient? http = null,
        Action<ProviderBuildError>? onError = null,
        Func<string, string?>? getEnvironment = null)
    {
        Validate();
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var providerName = ResolveProviderName();
        try
        {
            if (EmbeddingProviderProfiles.IsCompatible(providerName))
            {
                if (string.IsNullOrWhiteSpace(BaseUrl))
                {
                    onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.MissingBaseUrl));
                    return null;
                }
                var key = ResolveKey(getEnv);
                if (key is null && !AllowAnonymous)
                {
                    onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.MissingKey));
                    return null;
                }
                var embedder = new OpenAICompatibleEmbedder(
                    http ?? ProviderSupport.SharedHttpClient,
                    Model ?? EmbeddingProviderProfiles.CompatibleDefaultModel,
                    BaseUrl,
                    options: CreateHttpOptions(key));
                return Wrap(embedder);
            }
            if (!EmbeddingProviderProfiles.TryGet(providerName, out var profile))
            {
                onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.UnknownProvider));
                return null;
            }
            var resolvedKey = ResolveKey(getEnv, profile);
            if (resolvedKey is null && profile.RequiresKey && !AllowAnonymous)
            {
                onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.MissingKey));
                return null;
            }
            var model = Model ?? profile.DefaultModel
                ?? throw new InvalidOperationException($"embedding provider '{profile.Name}' has no default model");
            var baseUrl = BaseUrl ?? profile.DefaultBaseUrl
                ?? throw new InvalidOperationException($"embedding provider '{profile.Name}' has no default base URL");
            var built = new OpenAICompatibleEmbedder(
                http ?? ProviderSupport.SharedHttpClient,
                model,
                baseUrl,
                options: CreateHttpOptions(resolvedKey));
            return Wrap(built);
        }
        catch (Exception ex)
        {
            onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.BuildError, ex));
            return null;
        }
    }

    /// <summary>Like <see cref="Build"/> but throws <see cref="ProviderConfigException"/> when unavailable.</summary>
    public IEmbedder BuildRequired(
        HttpClient? http = null,
        Action<ProviderBuildError>? onError = null,
        Func<string, string?>? getEnvironment = null)
    {
        ProviderBuildError? captured = null;
        var embedder = Build(http, error =>
        {
            captured ??= error;
            onError?.Invoke(error);
        }, getEnvironment);
        if (embedder is not null)
        {
            return embedder;
        }
        var error = captured ?? new ProviderBuildError(ProviderErrorReasons.UnknownProvider);
        throw new ProviderConfigException(
            error.Reason, ResolveProviderName(), Model, error.Exception);
    }

    private IEmbedder Wrap(IEmbedder embedder)
    {
        var shouldWrap = Timeout > TimeSpan.Zero ||
                         RetryAttempts > 1 ||
                         RetryBackoff > TimeSpan.Zero ||
                         MinInterval > TimeSpan.Zero;
        return shouldWrap
            ? new ResilientEmbedder(embedder, Timeout, RetryAttempts, RetryBackoff, MinInterval)
            : embedder;
    }

    private LLMHttpOptions CreateHttpOptions(string? key) => new()
    {
        ApiKey = key,
        AuthHeader = AuthHeader,
        AuthScheme = AuthScheme,
        RawKey = RawKey,
    };

    private string? ResolveKey(Func<string, string?> getEnv, EmbeddingProviderProfile? profile = null)
    {
        if (ApiKey is not null)
        {
            return string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim();
        }
        if (!string.IsNullOrWhiteSpace(ApiKeyEnv))
        {
            var value = getEnv(ApiKeyEnv);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        if (profile is not null)
        {
            foreach (var variable in profile.ApiKeyEnvVars)
            {
                var value = getEnv(variable);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }
        return null;
    }

    private string ResolveProviderName()
    {
        var name = (Provider ?? "").Trim().ToLowerInvariant().Replace('_', '-');
        if (name.Length > 0)
        {
            return EmbeddingProviderProfiles.Aliases.TryGetValue(name, out var alias) ? alias : name;
        }
        var host = (BaseUrl ?? "").ToLowerInvariant();
        return host.Contains("openrouter.ai", StringComparison.Ordinal) ? "openrouter" : "openai";
    }

    private void Validate()
    {
        if (Provider is not null && string.IsNullOrWhiteSpace(Provider))
        {
            throw new ArgumentException("Provider must be a non-empty string or null.", nameof(Provider));
        }
        if (ApiKeyEnv is not null && string.IsNullOrWhiteSpace(ApiKeyEnv))
        {
            throw new ArgumentException("ApiKeyEnv must be a non-empty string or null.", nameof(ApiKeyEnv));
        }
        if (Timeout <= TimeSpan.Zero && Timeout != System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(Timeout), "Timeout must be positive.");
        }
        if (RetryAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(RetryAttempts), "RetryAttempts must be at least 1.");
        }
        if (RetryBackoff < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RetryBackoff), "RetryBackoff must be non-negative.");
        }
        if (MinInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MinInterval), "MinInterval must be non-negative.");
        }
    }
}

internal sealed record EmbeddingProviderProfile(
    string Name,
    string DefaultBaseUrl,
    string DefaultModel,
    string[] ApiKeyEnvVars,
    bool RequiresKey = true);

internal static class EmbeddingProviderProfiles
{
    public const string CompatibleDefaultModel = "text-embedding-3-small";

    private static readonly Dictionary<string, EmbeddingProviderProfile> Profiles = new(StringComparer.Ordinal)
    {
        ["openai"] = new("openai", "https://api.openai.com/v1", "text-embedding-3-small", ["OPENAI_API_KEY"]),
        ["openrouter"] = new("openrouter", "https://openrouter.ai/api/v1", "openai/text-embedding-3-small", ["OPENROUTER_API_KEY"]),
        ["mistral"] = new("mistral", "https://api.mistral.ai/v1", "mistral-embed", ["MISTRAL_API_KEY"]),
        ["together"] = new("together", "https://api.together.xyz/v1", "BAAI/bge-large-en-v1.5", ["TOGETHER_API_KEY"]),
        ["fireworks"] = new("fireworks", "https://api.fireworks.ai/inference/v1", "nomic-ai/nomic-embed-text-v1.5", ["FIREWORKS_API_KEY"]),
        ["qwen"] = new("qwen", "https://dashscope.aliyuncs.com/compatible-mode/v1", "text-embedding-v2", ["QWEN_API_KEY"]),
        ["nvidia"] = new("nvidia", "https://integrate.api.nvidia.com/v1", "nvidia/llama-3.2-nv-embedqa-1b-v2", ["NVIDIA_API_KEY"]),
    };

    public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["openai-compatible"] = "openai-compatible",
        ["compatible"] = "openai-compatible",
        ["custom"] = "openai-compatible",
        ["local"] = "openai-compatible",
        ["vllm"] = "openai-compatible",
        ["lmstudio"] = "openai-compatible",
    };

    public static bool TryGet(string name, out EmbeddingProviderProfile profile) =>
        Profiles.TryGetValue(name, out profile!);

    public static bool IsCompatible(string name) =>
        string.Equals(name, "openai-compatible", StringComparison.Ordinal);
}
