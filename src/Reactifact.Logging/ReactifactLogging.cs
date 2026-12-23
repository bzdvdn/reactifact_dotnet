using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace Reactifact.Logging;

/// <summary>One-call configuration and ASP.NET/ILoggingBuilder integration for Reactifact logging.</summary>
public static class ReactifactLogging
{
    /// <summary>
    /// Configures Reactifact logging for a console app or library host, sets
    /// <see cref="ReactifactLog.DefaultFactory"/> and returns a disposable
    /// handle that restores the previous default. Reads
    /// <c>Reactifact:Logging</c> when configuration is supplied plus
    /// <c>REACTIFACT_LOG_*</c>/<c>LOG_LEVEL</c> environment overrides.
    /// </summary>
    public static LoggingHandle Configure(
        Action<ReactifactLoggingOptions>? configure = null,
        IConfiguration? configuration = null,
        string section = "Reactifact:Logging")
    {
        var options = ReactifactLoggingOptions.FromConfiguration(configuration, section);
        configure?.Invoke(options);
        options.Validate();
        var previous = ReactifactLog.DefaultFactory;
        var factory = LoggerFactory.Create(builder => builder.AddReactifactLogging(options));
        ReactifactLog.DefaultFactory = factory;
        return new LoggingHandle(factory, previous);
    }

    /// <summary>Configures logging using only environment settings (<c>REACTIFACT_LOG_*</c> / <c>LOG_LEVEL</c>).</summary>
    public static LoggingHandle ConfigureFromEnvironment() => Configure();

    /// <summary>Adds Reactifact console/file sinks from configuration and optional overrides to an <see cref="ILoggingBuilder"/>.</summary>
    public static ILoggingBuilder AddReactifactLogging(
        this ILoggingBuilder builder,
        IConfiguration? configuration = null,
        Action<ReactifactLoggingOptions>? configure = null,
        string section = "Reactifact:Logging")
    {
        var options = ReactifactLoggingOptions.FromConfiguration(configuration, section);
        configure?.Invoke(options);
        return builder.AddReactifactLogging(options);
    }

    /// <summary>Adds Reactifact console/file sinks using explicit options.</summary>
    public static ILoggingBuilder AddReactifactLogging(this ILoggingBuilder builder, ReactifactLoggingOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        builder.SetMinimumLevel(options.Level);
        foreach (var pair in options.Categories)
        {
            builder.AddFilter(pair.Key, pair.Value);
        }
        if (options.Console)
        {
            builder.AddConsoleFormatter<ReactifactConsoleFormatter, ConsoleFormatterOptions>();
            builder.AddConsoleFormatter<ReactifactJsonFormatter, ConsoleFormatterOptions>();
            builder.AddConsole(console =>
            {
                console.FormatterName = options.Format == "json"
                    ? ReactifactJsonFormatter.FormatterName
                    : ReactifactConsoleFormatter.FormatterName;
            });
        }
        if (options.File is { } file && !string.IsNullOrWhiteSpace(file.Path))
        {
            builder.AddProvider(new ReactifactFileLoggerProvider(file, options.Format));
        }
        return builder;
    }
}
