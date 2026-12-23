using System.Text.Json;
using Reactifact;
using Microsoft.Extensions.Logging;

namespace Reactifact.Logging;

internal static class LogLineFormatter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Human(DateTimeOffset timestamp, LogLevel level, string category, string message, Exception? exception)
    {
        var baseLine = $"{timestamp.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ} {LevelText(level),-5} {category} — {message}";
        var extras = LogContext.Current;
        if (extras.Count > 0)
        {
            var ordered = new List<string>();
            foreach (var key in new[] { "run_id", "session_id", "generation", "agent", "request_id" })
            {
                if (extras.TryGetValue(key, out var value) && value is not null)
                {
                    ordered.Add($"{key}={value}");
                }
            }
            foreach (var pair in extras.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (pair.Value is not null && !ordered.Any(item => item.StartsWith(pair.Key + "=", StringComparison.Ordinal)))
                {
                    ordered.Add($"{pair.Key}={pair.Value}");
                }
            }
            if (ordered.Count > 0)
            {
                baseLine += $"  [{string.Join(" ", ordered)}]";
            }
        }
        if (exception is not null)
        {
            baseLine += Environment.NewLine + exception;
        }
        return baseLine;
    }

    public static string Json(DateTimeOffset timestamp, LogLevel level, string category, string message, Exception? exception,
        object? state = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["timestamp"] = timestamp.ToUniversalTime().ToString("O"),
            ["level"] = level.ToString(),
            ["logger"] = category,
            ["message"] = message,
        };
        if (state is IEnumerable<KeyValuePair<string, object?>> fields)
        {
            foreach (var pair in fields)
            {
                if (pair.Key == "{OriginalFormat}" || pair.Value is null ||
                    payload.ContainsKey(pair.Key))
                {
                    continue;
                }
                payload[pair.Key] = Normalize(pair.Value);
            }
        }
        foreach (var pair in LogContext.Current)
        {
            if (pair.Value is not null)
            {
                payload[pair.Key] = Normalize(pair.Value);
            }
        }
        if (exception is not null)
        {
            payload["exception"] = exception.ToString();
        }
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static object? Normalize(object? value) => value switch
    {
        null or string or bool or byte or short or int or long or float or double or decimal or Guid or DateTime or DateTimeOffset => value,
        _ => value.ToString(),
    };

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => "NONE",
    };
}
