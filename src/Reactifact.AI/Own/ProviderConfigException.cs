namespace Reactifact.AI;

/// <summary>Thrown by <c>BuildRequired</c> when a provider specification cannot be built.</summary>
public sealed class ProviderConfigException : Exception
{
    /// <summary>Creates a configuration exception.</summary>
    /// <param name="reason">Reason code from <see cref="ProviderErrorReasons"/>.</param>
    /// <param name="provider">Resolved provider name.</param>
    /// <param name="model">Configured model id, when available.</param>
    /// <param name="innerException">Underlying build exception, when available.</param>
    public ProviderConfigException(
        string reason,
        string provider,
        string? model = null,
        Exception? innerException = null)
        : base($"cannot build provider '{provider}'{(string.IsNullOrWhiteSpace(model) ? "" : $" ({model})")}: {reason}", innerException)
    {
        Reason = reason;
        Provider = provider;
        Model = model;
    }

    /// <summary>Reason code from <see cref="ProviderErrorReasons"/>.</summary>
    public string Reason { get; }

    /// <summary>Resolved provider name.</summary>
    public string Provider { get; }

    /// <summary>Configured model id, when available.</summary>
    public string? Model { get; }
}
