using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Reactifact.Logging;

/// <summary>One-JSON-object-per-line console formatter with flattened correlation fields.</summary>
public sealed class ReactifactJsonFormatter : ConsoleFormatter
{
    /// <summary>Formatter name used in configuration.</summary>
    public const string FormatterName = "reactifact-json";

    /// <summary>Creates the formatter.</summary>
    public ReactifactJsonFormatter(IOptionsMonitor<ConsoleFormatterOptions> options) : base(FormatterName)
    {
        _ = options;
    }

    /// <inheritdoc />
    public override void Write<TState>(
        in LogEntry<TState> logEntry,
        IExternalScopeProvider? scopeProvider,
        TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(textWriter);
        var message = logEntry.Formatter(logEntry.State, logEntry.Exception);
        textWriter.WriteLine(LogLineFormatter.Json(
            DateTimeOffset.UtcNow, logEntry.LogLevel, logEntry.Category, message, logEntry.Exception, logEntry.State));
    }
}
