namespace Reactifact.AI;

/// <summary>
/// Declarative LLM provider specification: one immutable value that builds an
/// <see cref="ILLMProvider"/> or returns <c>null</c> with a reported reason,
/// mirroring the Python <c>LLMSpec</c>.
/// </summary>
public sealed record LLMSpec
{
    private static readonly string[] EnvironmentFields =
    [
        "provider", "model", "model_name", "base_url", "api_key", "api_key_env",
        "temperature", "max_tokens", "timeout", "timeout_seconds", "retry_attempts",
        "retry_backoff", "min_interval", "auth_header", "auth_scheme", "raw_key",
        "extra_headers", "extra_body", "stream_usage", "allow_anonymous",
    ];

    /// <summary>Provider name: openai, openrouter, anthropic, gemini, ollama, compatible, etc.</summary>
    public string? Provider { get; init; }

    /// <summary>Model id; provider default is used when null.</summary>
    public string? Model { get; init; }

    /// <summary>Base URL; provider default is used when null.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Explicit API key (not included in <see cref="Describe"/>).</summary>
    public string? ApiKey { get; init; }

    /// <summary>Environment variable name holding the API key.</summary>
    public string? ApiKeyEnv { get; init; }

    /// <summary>Sampling temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Maximum output tokens.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>Per-call timeout (default 60 seconds; zero or infinite disables it).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Maximum attempts per completion (default 3).</summary>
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

    /// <summary>Additional headers sent with every request.</summary>
    public IReadOnlyDictionary<string, string> ExtraHeaders { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Additional top-level JSON fields merged into request bodies.</summary>
    public IReadOnlyDictionary<string, object?> ExtraBody { get; init; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>Whether streaming requests ask for usage (when the provider supports it).</summary>
    public bool StreamUsage { get; init; } = true;

    /// <summary>Allow local/self-hosted endpoints without an API key.</summary>
    public bool AllowAnonymous { get; init; }

    /// <summary>Whether a provider profile (provider, model or base URL) was supplied.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Provider) ||
        !string.IsNullOrWhiteSpace(Model) ||
        !string.IsNullOrWhiteSpace(BaseUrl);

    /// <summary>Reads a spec from settings keys, optionally prefixed (for example <c>llm_</c>).</summary>
    public static LLMSpec? FromMapping(IReadOnlyDictionary<string, object?> values, string prefix = "")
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
        return new LLMSpec
        {
            Provider = provider,
            Model = model,
            BaseUrl = baseUrl,
            ApiKey = apiKey,
            ApiKeyEnv = apiKeyEnv,
            Temperature = ProviderMapping.GetDouble(normalized, prefix, "temperature"),
            MaxTokens = ProviderMapping.GetInt(normalized, prefix, "max_tokens"),
            Timeout = TimeSpan.FromSeconds(timeout),
            RetryAttempts = ProviderMapping.GetInt(normalized, prefix, "retry_attempts") ?? 3,
            RetryBackoff = TimeSpan.FromSeconds(retryBackoff),
            MinInterval = TimeSpan.FromSeconds(minInterval),
            AuthHeader = ProviderMapping.GetString(normalized, prefix, "auth_header"),
            AuthScheme = ProviderMapping.GetString(normalized, prefix, "auth_scheme"),
            RawKey = ProviderMapping.GetBool(normalized, prefix, "raw_key") ?? false,
            ExtraHeaders = ProviderMapping.GetStringMap(normalized, prefix, "extra_headers"),
            ExtraBody = ProviderMapping.GetObjectMap(normalized, prefix, "extra_body"),
            StreamUsage = ProviderMapping.GetBool(normalized, prefix, "stream_usage") ?? true,
            AllowAnonymous = ProviderMapping.GetBool(normalized, prefix, "allow_anonymous") ?? false,
        };
    }

    /// <summary>Reads a spec from prefixed environment variables (default prefix <c>REACTIFACT_LLM_</c>).</summary>
    public static LLMSpec? FromEnvironment(
        string prefix = "REACTIFACT_LLM_",
        Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var values = ProviderMapping.FromEnvironment(prefix, getEnv, EnvironmentFields);
        return values.Count == 0 ? null : FromMapping(values, prefix);
    }

    /// <summary>
    /// Builds a spec from the convenient provider-specific environment
    /// variables used by Python examples: <c>OPENROUTER_*</c>, then
    /// <c>OPENAI_*</c>, then <c>AI_*</c>. Returns null when nothing is configured.
    /// </summary>
    public static LLMSpec? DetectEnvironment(Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var openRouterKey = getEnv("OPENROUTER_API_KEY");
        if (!string.IsNullOrWhiteSpace(openRouterKey))
        {
            return new LLMSpec
            {
                Provider = "openrouter",
                Model = getEnv("OPENROUTER_MODEL"),
                BaseUrl = getEnv("OPENROUTER_BASE_URL"),
                ApiKey = openRouterKey,
            };
        }
        var openAiKey = getEnv("OPENAI_API_KEY");
        var openAiBase = getEnv("OPENAI_BASE_URL");
        if (!string.IsNullOrWhiteSpace(openAiKey) || !string.IsNullOrWhiteSpace(openAiBase))
        {
            return new LLMSpec
            {
                Provider = string.IsNullOrWhiteSpace(openAiBase) ? "openai" : "openai-compatible",
                Model = getEnv("OPENAI_MODEL"),
                BaseUrl = openAiBase,
                ApiKey = openAiKey,
            };
        }
        var aiKey = getEnv("AI_API_KEY");
        var aiBase = getEnv("AI_BASE_URL");
        var aiModel = getEnv("AI_MODEL");
        if (!string.IsNullOrWhiteSpace(aiKey) || !string.IsNullOrWhiteSpace(aiBase) || !string.IsNullOrWhiteSpace(aiModel))
        {
            return new LLMSpec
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
    public LLMProviderDescription Describe(Func<string, string?>? getEnvironment = null)
    {
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var provider = ResolveProviderName();
        return new LLMProviderDescription
        {
            Provider = provider,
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
            MaxTokens = MaxTokens,
            Temperature = Temperature,
            StreamUsage = StreamUsage,
        };
    }

    /// <summary>
    /// Builds the configured provider, or returns <c>null</c> and reports the
    /// reason through <paramref name="onError"/>.
    /// </summary>
    /// <param name="http">Optional HTTP client; a new client is created when null.</param>
    /// <param name="onError">Optional availability error callback.</param>
    /// <param name="getEnvironment">Optional environment reader (defaults to process environment).</param>
    public ILLMProvider? Build(
        HttpClient? http = null,
        Action<ProviderBuildError>? onError = null,
        Func<string, string?>? getEnvironment = null)
    {
        Validate();
        var getEnv = getEnvironment ?? Environment.GetEnvironmentVariable;
        var providerName = ResolveProviderName();
        try
        {
            var provider = BuildCore(http, getEnv, providerName, onError);
            return provider;
        }
        catch (Exception ex)
        {
            onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.BuildError, ex));
            return null;
        }
    }

    /// <summary>Like <see cref="Build"/> but throws <see cref="ProviderConfigException"/> when unavailable.</summary>
    public ILLMProvider BuildRequired(
        HttpClient? http = null,
        Action<ProviderBuildError>? onError = null,
        Func<string, string?>? getEnvironment = null)
    {
        ProviderBuildError? captured = null;
        var provider = Build(http, error =>
        {
            captured ??= error;
            onError?.Invoke(error);
        }, getEnvironment);
        if (provider is not null)
        {
            return provider;
        }
        var error = captured ?? new ProviderBuildError(ProviderErrorReasons.UnknownProvider);
        throw new ProviderConfigException(
            error.Reason, ResolveProviderName(), Model, error.Exception);
    }

    private ILLMProvider? BuildCore(
        HttpClient? http,
        Func<string, string?> getEnv,
        string providerName,
        Action<ProviderBuildError>? onError)
    {
        if (LLMProviderProfiles.TryGet(providerName, out var profile))
        {
            return BuildWithProfile(http, getEnv, profile, onError);
        }
        if (LLMProviderProfiles.IsCompatible(providerName))
        {
            return BuildCompatible(http, getEnv, providerName, onError);
        }
        onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.UnknownProvider));
        return null;
    }

    private ILLMProvider? BuildCompatible(
        HttpClient? http,
        Func<string, string?> getEnv,
        string providerName,
        Action<ProviderBuildError>? onError)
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
        var client = http ?? new HttpClient();
        var options = CreateHttpOptions(key, extraBody: true, extraHeaders: true);
        var provider = new OpenAICompatibleLLMProvider(
            client,
            Model ?? "gpt-4o-mini",
            BaseUrl,
            options: options);
        return Wrap(provider, providerName);
    }

    private ILLMProvider? BuildWithProfile(
        HttpClient? http,
        Func<string, string?> getEnv,
        LLMProviderProfile profile,
        Action<ProviderBuildError>? onError)
    {
        if (!profile.RequiresKey && !AllowAnonymous)
        {
            AllowAnonymousCheck();
        }
        var key = ResolveKey(getEnv, profile);
        if (key is null && profile.RequiresKey && !AllowAnonymous)
        {
            onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.MissingKey));
            return null;
        }
        if (key is null && !profile.RequiresKey && profile.IsNativeAuth && !AllowAnonymous && !profile.AllowsAnonymousByDefault)
        {
            onError?.Invoke(new ProviderBuildError(ProviderErrorReasons.MissingKey));
            return null;
        }
        var model = Model ?? profile.DefaultModel
            ?? throw new InvalidOperationException($"provider '{profile.Name}' has no default model");
        var baseUrl = BaseUrl ?? profile.DefaultBaseUrl
            ?? throw new InvalidOperationException($"provider '{profile.Name}' has no default base URL");
        var httpOptions = CreateHttpOptions(
            key,
            extraBody: profile.SupportsExtraBody,
            extraHeaders: profile.SupportsExtraHeaders,
            defaultAuthHeader: profile.AuthHeader,
            defaultAuthScheme: profile.AuthScheme,
            defaultExtraBody: profile.DefaultExtraBody);
        var client = http ?? new HttpClient();
        ILLMProvider provider = profile.Kind switch
        {
            LLMProviderKind.Anthropic => new AnthropicLLMProvider(
                client, model, baseUrl, options: httpOptions),
            LLMProviderKind.Gemini => new GeminiLLMProvider(
                client, model, baseUrl, options: httpOptions),
            LLMProviderKind.Ollama => new OllamaLLMProvider(
                client, model, baseUrl, options: httpOptions),
            _ => new OpenAICompatibleLLMProvider(
                client, model, baseUrl, options: httpOptions),
        };
        return Wrap(provider, profile.Name);
    }

    private void AllowAnonymousCheck()
    {
        // Explicit no-op hook kept for readability of profile branches.
    }

    private ILLMProvider Wrap(ILLMProvider provider, string providerName)
    {
        var effective = provider;
        if (Temperature is not null || MaxTokens is not null)
        {
            effective = new LLMDefaultsProvider(effective, Temperature, MaxTokens);
        }
        var shouldWrap = Timeout > TimeSpan.Zero ||
                         RetryAttempts > 1 ||
                         RetryBackoff > TimeSpan.Zero ||
                         MinInterval > TimeSpan.Zero;
        return shouldWrap
            ? new ResilientLLMProvider(effective, Timeout, RetryAttempts, RetryBackoff, MinInterval)
            : effective;
    }

    private LLMHttpOptions CreateHttpOptions(
        string? key,
        bool extraBody,
        bool extraHeaders,
        string? defaultAuthHeader = null,
        string? defaultAuthScheme = null,
        IReadOnlyDictionary<string, object?>? defaultExtraBody = null)
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (extraBody && defaultExtraBody is not null)
        {
            foreach (var pair in defaultExtraBody)
            {
                body[pair.Key] = pair.Value;
            }
        }
        if (extraBody)
        {
            foreach (var pair in ExtraBody)
            {
                body[pair.Key] = pair.Value;
            }
        }
        return new LLMHttpOptions
        {
            ApiKey = key,
            AuthHeader = AuthHeader ?? defaultAuthHeader,
            AuthScheme = AuthScheme ?? defaultAuthScheme,
            RawKey = RawKey,
            ExtraHeaders = extraHeaders
                ? ExtraHeaders
                : new Dictionary<string, string>(StringComparer.Ordinal),
            ExtraBody = body,
        };
    }

    private string? ResolveKey(Func<string, string?> getEnv, LLMProviderProfile? profile = null)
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
            return null;
        }
        return null;
    }

    private string ResolveProviderName()
    {
        var name = (Provider ?? "").Trim().ToLowerInvariant().Replace('_', '-');
        if (name.Length > 0)
        {
            return name;
        }
        var host = (BaseUrl ?? "").ToLowerInvariant();
        if (host.Contains("openrouter.ai", StringComparison.Ordinal))
        {
            return "openrouter";
        }
        if (host.Contains("11434", StringComparison.Ordinal) || host.Contains("ollama", StringComparison.Ordinal))
        {
            return "ollama";
        }
        return "openai";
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
        if (MaxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTokens), "MaxTokens must be positive.");
        }
        if (Temperature is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Temperature), "Temperature must be non-negative.");
        }
    }
}

internal enum LLMProviderKind
{
    OpenAiCompatible,
    Anthropic,
    Gemini,
    Ollama,
}

internal sealed record LLMProviderProfile(
    string Name,
    LLMProviderKind Kind,
    string? DefaultBaseUrl,
    string? DefaultModel,
    string[] ApiKeyEnvVars,
    bool RequiresKey = true,
    bool SupportsExtraBody = true,
    bool SupportsExtraHeaders = true,
    string? AuthHeader = "Authorization",
    string? AuthScheme = "Bearer",
    bool IsNativeAuth = false,
    bool AllowsAnonymousByDefault = false,
    IReadOnlyDictionary<string, object?>? DefaultExtraBody = null);

internal static class LLMProviderProfiles
{
    private static readonly IReadOnlyDictionary<string, object?> OpenRouterExtraBody =
        new Dictionary<string, object?>
        {
            ["reasoning"] = new Dictionary<string, object?> { ["enabled"] = false },
        };

    private static readonly Dictionary<string, LLMProviderProfile> Profiles = new(StringComparer.Ordinal)
    {
        ["openai"] = Compat("openai", "https://api.openai.com/v1", "gpt-4o-mini", "OPENAI_API_KEY"),
        ["openrouter"] = new LLMProviderProfile(
            "openrouter", LLMProviderKind.OpenAiCompatible, "https://openrouter.ai/api/v1",
            "deepseek/deepseek-v4-flash", ["OPENROUTER_API_KEY"], DefaultExtraBody: OpenRouterExtraBody),
        ["deepseek"] = Compat("deepseek", "https://api.deepseek.com", "deepseek-chat", "DEEPSEEK_API_KEY"),
        ["groq"] = Compat("groq", "https://api.groq.com/openai/v1", "llama-3.3-70b-versatile", "GROQ_API_KEY"),
        ["mistral"] = Compat("mistral", "https://api.mistral.ai/v1", "mistral-large-latest", "MISTRAL_API_KEY"),
        ["together"] = Compat("together", "https://api.together.xyz/v1", "meta-llama/Llama-3.3-70B-Instruct-Turbo", "TOGETHER_API_KEY"),
        ["fireworks"] = Compat("fireworks", "https://api.fireworks.ai/inference/v1", "accounts/fireworks/models/llama-v3p1-70b-instruct", "FIREWORKS_API_KEY"),
        ["cerebras"] = Compat("cerebras", "https://api.cerebras.ai/v1", "llama-3.3-70b", "CEREBRAS_API_KEY"),
        ["qwen"] = Compat("qwen", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", "QWEN_API_KEY"),
        ["nvidia"] = Compat("nvidia", "https://integrate.api.nvidia.com/v1", "meta/llama-3.3-70b-instruct", "NVIDIA_API_KEY"),
        ["perplexity"] = Compat("perplexity", "https://api.perplexity.ai", "sonar-pro", "PERPLEXITY_API_KEY"),
        ["xai"] = Compat("xai", "https://api.x.ai/v1", "grok-4", "XAI_API_KEY"),
        ["zai"] = Compat("zai", "https://api.z.ai/api/paas/v4", "glm-4.6", "ZAI_API_KEY"),
        ["github-models"] = Compat("github-models", "https://models.github.ai/v1", "gpt-4o-mini",
            "GITHUB_TOKEN", "GITHUB_API_KEY"),
        ["anthropic"] = new LLMProviderProfile(
            "anthropic", LLMProviderKind.Anthropic, "https://api.anthropic.com", "claude-3-5-sonnet-latest",
            ["ANTHROPIC_API_KEY"], SupportsExtraBody: false, AuthHeader: "x-api-key", AuthScheme: null,
            IsNativeAuth: true),
        ["gemini"] = new LLMProviderProfile(
            "gemini", LLMProviderKind.Gemini, "https://generativelanguage.googleapis.com", "gemini-2.0-flash",
            ["GEMINI_API_KEY"], SupportsExtraBody: false, SupportsExtraHeaders: false,
            AuthHeader: null, AuthScheme: null, IsNativeAuth: true),
        ["ollama"] = new LLMProviderProfile(
            "ollama", LLMProviderKind.Ollama, "http://localhost:11434", "qwen2.5:7b",
            [], RequiresKey: false, AuthHeader: "Authorization", AuthScheme: "Bearer",
            AllowsAnonymousByDefault: true),
    };

    private static readonly HashSet<string> CompatibleNames = new(StringComparer.Ordinal)
    {
        "openai-compatible", "compatible", "custom", "local", "vllm", "lmstudio",
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["claude"] = "anthropic",
        ["google"] = "gemini",
        ["github"] = "github-models",
        ["nvidia-nim"] = "nvidia",
        ["nvidia-nim-llm"] = "nvidia",
    };

    private static LLMProviderProfile Compat(
        string name,
        string baseUrl,
        string model,
        params string[] envVars) =>
        new(name, LLMProviderKind.OpenAiCompatible, baseUrl, model, envVars);

    public static bool TryGet(string name, out LLMProviderProfile profile)
    {
        var normalized = Aliases.TryGetValue(name, out var alias) ? alias : name;
        return Profiles.TryGetValue(normalized, out profile!);
    }

    public static bool IsCompatible(string name)
    {
        var normalized = Aliases.TryGetValue(name, out var alias) ? alias : name;
        return CompatibleNames.Contains(normalized);
    }
}
