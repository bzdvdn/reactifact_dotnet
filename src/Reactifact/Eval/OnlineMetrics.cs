using System.Text.Json;

namespace Reactifact;

/// <summary>Built-in trace-level online evaluators (no context rehydration required).</summary>
public static class OnlineMetrics
{
    /// <summary>Score 1 when the run's outputs contain a non-empty value under <paramref name="key"/>.</summary>
    public static OnlineEvalMetric OutputPresent(string key = "answer") =>
        new($"output_present[{key}]", input =>
        {
            if (!input.Outputs.TryGetValue(key, out var value))
            {
                return 0.0;
            }
            if (value is string text)
            {
                return string.IsNullOrWhiteSpace(text) ? 0.0 : 1.0;
            }
            return value is null ? 0.0 : 1.0;
        });

    /// <summary>Score 1 when no agent span in the run failed; null when no trace is present.</summary>
    public static OnlineEvalMetric NoErrors() =>
        new("no_errors", input =>
        {
            if (input.Trace is null)
            {
                return null;
            }
            return input.Trace.Spans.Any(span => !string.IsNullOrEmpty(span.Error)) ? 0.0 : 1.0;
        });

    /// <summary>
    /// Compares the run's step sequence with a reference trajectory stored in
    /// <see cref="OnlineEvalInput.ReferenceOutputs"/>.
    /// </summary>
    public static OnlineEvalMetric TrajectoryMatch(
        string mode = "strict",
        string steps = "agents",
        string referenceKey = "trajectory")
    {
        if (mode is not ("strict" or "unordered" or "subset" or "superset"))
        {
            throw new ArgumentOutOfRangeException(nameof(mode),
                "trajectory mode must be strict, unordered, subset or superset");
        }
        if (steps is not ("agents" or "events" or "reads" or "writes"))
        {
            throw new ArgumentOutOfRangeException(nameof(steps),
                "trajectory steps must be agents, events, reads or writes");
        }
        return new OnlineEvalMetric($"trajectory_{mode}_match", input =>
        {
            if (!input.ReferenceOutputs.TryGetValue(referenceKey, out var raw) || raw is null)
            {
                return null;
            }
            var expected = ReadSteps(raw);
            var actual = ExtractSteps(input.Trace, steps);
            var ok = mode switch
            {
                "strict" => actual.SequenceEqual(expected, StringComparer.Ordinal),
                "unordered" => CounterEqual(actual, expected, subset: false),
                "subset" => CounterEqual(actual, expected, subset: true),
                _ => CounterEqual(expected, actual, subset: true),
            };
            return ok ? 1.0 : 0.0;
        });
    }

    private static List<string> ExtractSteps(RunTrace? trace, string kind)
    {
        if (trace is null)
        {
            return [];
        }
        return kind switch
        {
            "agents" => trace.Spans.Select(span => span.Node).ToList(),
            "events" => trace.Spans.Select(span => span.Trigger is null
                ? ""
                : EventName(span.Trigger.Type)).ToList(),
            "reads" => trace.Spans.SelectMany(span => span.Reads)
                .Select(reference => $"{DefaultOp(reference.OpType, "read")}:{ShortType(reference.Type)}").ToList(),
            _ => trace.Spans.SelectMany(span => span.WriteRefs)
                .Select(reference => $"{DefaultOp(reference.OpType, "write")}:{ShortType(reference.Type)}").ToList(),
        };
    }

    private static string EventName(EventType type) => type switch
    {
        EventType.ArtifactCreated => "artifact_created",
        EventType.ArtifactUpdated => "artifact_updated",
        EventType.ArtifactDeleted => "artifact_deleted",
        EventType.ArtifactStale => "artifact_stale",
        _ => type.ToString().ToLowerInvariant(),
    };

    private static string DefaultOp(string opType, string fallback) =>
        string.IsNullOrWhiteSpace(opType) ? fallback : opType;

    private static string ShortType(string type)
    {
        var index = type.LastIndexOf('.');
        return index >= 0 ? type[(index + 1)..] : type;
    }

    private static List<string> ReadSteps(object raw)
    {
        if (raw is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array)
            {
                throw new ValueErrorException($"trajectory reference '{element.GetRawText()}' is not an array");
            }
            return element.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString() ?? ""
                : item.GetRawText()).ToList();
        }
        if (raw is IEnumerable<string> strings)
        {
            return strings.Select(item => item ?? "").ToList();
        }
        if (raw is System.Collections.IEnumerable sequence && raw is not string)
        {
            return sequence.Cast<object?>().Select(item => Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToList();
        }
        throw new ValueErrorException("trajectory reference must be a sequence of strings");
    }

    private static bool CounterEqual(IReadOnlyList<string> actual, IReadOnlyList<string> expected, bool subset)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in expected)
        {
            counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        foreach (var item in actual)
        {
            var remaining = counts.GetValueOrDefault(item);
            if (remaining <= 0)
            {
                return false;
            }
            counts[item] = remaining - 1;
        }
        return true;
    }

    private sealed class ValueErrorException(string message) : Exception(message);
}
