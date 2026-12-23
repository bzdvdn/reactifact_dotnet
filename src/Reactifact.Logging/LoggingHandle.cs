using Microsoft.Extensions.Logging;

namespace Reactifact.Logging;

/// <summary>Handle owning a configured logger factory and restoring the previous default when disposed.</summary>
public sealed class LoggingHandle : IDisposable
{
    private readonly ILoggerFactory? _previous;
    private bool _disposed;

    internal LoggingHandle(ILoggerFactory factory, ILoggerFactory? previous)
    {
        Factory = factory;
        _previous = previous;
    }

    /// <summary>Configured logger factory.</summary>
    public ILoggerFactory Factory { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (ReferenceEquals(ReactifactLog.DefaultFactory, Factory))
        {
            ReactifactLog.DefaultFactory = _previous;
        }
        Factory.Dispose();
    }
}
