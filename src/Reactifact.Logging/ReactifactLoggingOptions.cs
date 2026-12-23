using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Reactifact.Logging;

/// <summary>Configuration for Reactifact logging (console/file sinks, format, levels and category overrides).</summary>
public sealed class ReactifactLoggingOptions
{
    /// <summary>Minimum log level (default <see cref="LogLevel.Information"/>).</summary>
    public LogLevel Level { get; set; } = LogLevel.Information;

    /// <summary>Output format: <c>human</c> (default) or <c>json</c>.</summary>
    public string Format { get; set; } = "human";

    /// <summary>Enable the console sink (default true).</summary>
    public bool Console { get; set; } = true;

    /// <summary>Optional rolling file sink; disabled when null or when <see cref="LogFileOptions.Path"/> is empty.</summary>
    public LogFileOptions? File { get; set; }

    /// <summary>Per-category minimum level overrides (category prefix or full name).</summary>
    public Dictionary<string, LogLevel> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Binds options from an <see cref="IConfiguration"/> section, for example
    /// <c>Reactifact:Logging</c>. Then applies environment overrides
    /// (<c>REACTIFACT_LOG_*</c>, with <c>LOG_LEVEL</c>/<c>LOG_FORMAT</c> fallbacks).
    /// </summary>
    public static ReactifactLoggingOptions FromConfiguration(
        IConfiguration? configuration = null,
        string sectionName = "Reactifact:Logging",
        bool applyEnvironment = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        var options = new ReactifactLoggingOptions();
        if (configuration is not null)
        {
            var section = configuration.GetSection(sectionName);
            if (section.Exists())
            {
                if (!string.IsNullOrWhiteSpace(section["Level"]))
                {
                    options.Level = ParseLevel(section["Level"], LogLevel.Information);
                }
                if (!string.IsNullOrWhiteSpace(section["Format"]))
                {
                    options.Format = section["Format"]!.Trim().ToLowerInvariant();
                }
                if (bool.TryParse(section["Console"], out var console))
                {
                    options.Console = console;
                }
                foreach (var child in section.GetSection("Categories").GetChildren())
                {
                    if (!string.IsNullOrWhiteSpace(child.Value))
                    {
                        options.Categories[child.Key] = ParseLevel(child.Value, options.Level);
                    }
                }
                var fileSection = section.GetSection("File");
                if (fileSection.Exists() && !string.IsNullOrWhiteSpace(fileSection["Path"]))
                {
                    options.File = new LogFileOptions
                    {
                        Path = fileSection["Path"]!,
                        Rolling = string.IsNullOrWhiteSpace(fileSection["Rolling"])
                            ? "day"
                            : fileSection["Rolling"]!.Trim().ToLowerInvariant(),
                        RetainDays = int.TryParse(fileSection["RetainDays"], out var retain) ? retain : 7,
                    };
                }
            }
        }
        if (applyEnvironment)
        {
            options.ApplyEnvironment();
        }
        return options;
    }

    /// <summary>Applies <c>REACTIFACT_LOG_*</c> (and <c>LOG_LEVEL</c>/<c>LOG_FORMAT</c>) environment overrides.</summary>
    public ReactifactLoggingOptions ApplyEnvironment()
    {
        Level = ParseLevel(Env("REACTIFACT_LOG_LEVEL", Env("LOG_LEVEL", null)), Level);
        var format = Env("REACTIFACT_LOG_FORMAT", Env("LOG_FORMAT", null));
        if (!string.IsNullOrWhiteSpace(format))
        {
            Format = format.Trim().ToLowerInvariant();
        }
        if (bool.TryParse(Env("REACTIFACT_LOG_CONSOLE", null), out var console))
        {
            Console = console;
        }
        var filePath = Env("REACTIFACT_LOG_FILE", null);
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            File ??= new LogFileOptions();
            File.Path = filePath;
            var rolling = Env("REACTIFACT_LOG_FILE_ROLLING", null);
            if (!string.IsNullOrWhiteSpace(rolling))
            {
                File.Rolling = rolling.Trim().ToLowerInvariant();
            }
            if (int.TryParse(Env("REACTIFACT_LOG_RETAIN_DAYS", null), out var retain))
            {
                File.RetainDays = retain;
            }
        }
        return this;
    }

    /// <summary>Validates options before building the logger factory.</summary>
    public void Validate()
    {
        if (Format is not ("human" or "json"))
        {
            throw new ArgumentException("Format must be 'human' or 'json'", nameof(Format));
        }
        File?.Validate();
    }

    /// <summary>Parses a level name (Trace/Debug/Information/Warning/Error/Critical/None, case-insensitive).</summary>
    public static LogLevel ParseLevel(string? value, LogLevel fallback) =>
        Enum.TryParse<LogLevel>(value?.Trim(), ignoreCase: true, out var level) ? level : fallback;

    private static string? Env(string name, string? fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
