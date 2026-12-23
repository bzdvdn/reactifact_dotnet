using System.Text;
using Microsoft.Extensions.Logging;

namespace Reactifact.Logging;

/// <summary>Simple rolling file logger provider using the same human/JSON format as the console sink.</summary>
public sealed class ReactifactFileLoggerProvider : ILoggerProvider
{
    private readonly LogFileOptions _options;
    private readonly string _format;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateOnly _date;

    /// <summary>Creates a file logger provider.</summary>
    /// <param name="options">File sink options.</param>
    /// <param name="format">Format: <c>human</c> or <c>json</c>.</param>
    public ReactifactFileLoggerProvider(LogFileOptions options, string format = "human")
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        if (format is not ("human" or "json"))
        {
            throw new ArgumentException("format must be 'human' or 'json'", nameof(format));
        }
        _format = format;
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception,
        object? state = null)
    {
        _ = eventId;
        var now = DateTimeOffset.UtcNow;
        var line = _format == "json"
            ? LogLineFormatter.Json(now, level, category, message, exception, state)
            : LogLineFormatter.Human(now, level, category, message, exception);
        lock (_gate)
        {
            EnsureWriter(DateOnly.FromDateTime(now.UtcDateTime));
            _writer!.WriteLine(line);
        }
    }

    private void EnsureWriter(DateOnly date)
    {
        if (_writer is not null && (_options.Rolling != "day" || date == _date))
        {
            return;
        }
        _writer?.Dispose();
        _writer = null;
        var path = ResolvePath(date);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _writer = new StreamWriter(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false))
        { AutoFlush = true };
        _date = date;
        CleanupOldFiles(path, date);
    }

    private string ResolvePath(DateOnly date)
    {
        var full = Path.GetFullPath(_options.Path);
        if (_options.Rolling != "day")
        {
            return full;
        }
        var directory = Path.GetDirectoryName(full)!;
        var stem = Path.GetFileNameWithoutExtension(full);
        var extension = Path.GetExtension(full);
        return Path.Combine(directory, $"{stem}-{date:yyyyMMdd}{extension}");
    }

    private void CleanupOldFiles(string currentPath, DateOnly today)
    {
        if (_options.RetainDays <= 0 || _options.Rolling != "day")
        {
            return;
        }
        var directory = Path.GetDirectoryName(currentPath)!;
        var stem = Path.GetFileNameWithoutExtension(Path.GetFullPath(_options.Path));
        var extension = Path.GetExtension(Path.GetFullPath(_options.Path));
        var cutoff = today.AddDays(-_options.RetainDays);
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, $"{stem}-*{extension}"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var suffix = name[(stem.Length + 1)..];
                if (DateOnly.TryParseExact(suffix, "yyyyMMdd", out var date) && date < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (IOException)
        {
            // Best-effort retention cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort retention cleanup.
        }
    }

    private sealed class FileLogger(ReactifactFileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }
            owner.Write(category, logLevel, eventId, formatter(state, exception), exception, state);
        }
    }
}
