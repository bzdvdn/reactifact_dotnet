namespace Reactifact.AI;

/// <summary>Reason codes reported when an <see cref="LLMSpec"/> or <see cref="EmbeddingSpec"/> cannot be built.</summary>
public static class ProviderErrorReasons
{
    /// <summary>A required API key was not supplied or its env variable is empty.</summary>
    public const string MissingKey = "missing_key";

    /// <summary>A compatible endpoint was requested without a base URL.</summary>
    public const string MissingBaseUrl = "missing_base_url";

    /// <summary>The configured provider name is not supported.</summary>
    public const string UnknownProvider = "unknown_provider";

    /// <summary>The provider factory threw while constructing the instance.</summary>
    public const string BuildError = "build_error";
}
