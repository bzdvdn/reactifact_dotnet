using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Reactifact;

/// <summary>
/// Creates loggers for framework components. Resolution order: the
/// <see cref="RuntimeResources.LoggerFactory"/>, a fallback
/// <see cref="IServiceProvider"/> logger factory, the configured
/// <see cref="DefaultFactory"/>, then <see cref="NullLoggerFactory"/> (silent
/// by default — a library never writes to stderr unless the app opts in).
/// </summary>
public static class ReactifactLog
{
    private static ILoggerFactory? _defaultFactory;

    /// <summary>Application-wide default logger factory used when resources do not carry one.</summary>
    public static ILoggerFactory? DefaultFactory
    {
        get => Volatile.Read(ref _defaultFactory);
        set => Volatile.Write(ref _defaultFactory, value);
    }

    /// <summary>Creates a logger from the configured default factory (or a null logger).</summary>
    public static ILogger CreateLogger(string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        return (DefaultFactory ?? NullLoggerFactory.Instance).CreateLogger(category);
    }

    /// <summary>Creates a logger preferring the resources and their service provider.</summary>
    public static ILogger CreateLogger(RuntimeResources? resources, string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ILoggerFactory? factory = resources?.LoggerFactory;
        if (factory is null && resources?.Services is { } services)
        {
            try
            {
                factory = services.GetService(typeof(ILoggerFactory)) as ILoggerFactory;
            }
            catch (ObjectDisposedException)
            {
                // A disposed fallback provider must never break a run.
            }
        }
        factory ??= DefaultFactory;
        return (factory ?? NullLoggerFactory.Instance).CreateLogger(category);
    }
}
