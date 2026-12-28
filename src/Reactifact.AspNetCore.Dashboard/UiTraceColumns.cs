using System.Globalization;
using System.Text.Json;

namespace Reactifact.AspNetCore;

/// <summary>Extracts configured <see cref="TraceColumn"/> values from run traces.</summary>
internal static class UiTraceColumns
{
    public static IReadOnlyDictionary<string, string> Extract(
        IReadOnlyList<TraceColumn> columns,
        RunTrace trace,
        IReadOnlyList<RunTrace> allTraces,
        int maxSpansPerTrace = 0)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            fields[column.Label] = column.Source == TraceColumnSource.Timeline
                ? ExtractTimeline(trace, column, maxSpansPerTrace)
                : ExtractArtifact(column, trace, allTraces, maxSpansPerTrace);
        }
        return fields;
    }

    private static string ExtractArtifact(
        TraceColumn column,
        RunTrace trace,
        IReadOnlyList<RunTrace> allTraces,
        int maxSpansPerTrace)
    {
        var traces = ResolveTraces(column, trace, allTraces);
        var candidates = new List<ArtifactRef>();
        var seen = new HashSet<(string Id, int Version, string? Data)>();
        foreach (var candidateTrace in traces)
        {
            var scanned = maxSpansPerTrace > 0
                ? candidateTrace.Spans.Take(maxSpansPerTrace)
                : candidateTrace.Spans;
            foreach (var span in scanned)
            {
                if (column.Agent is not null &&
                    !string.Equals(span.Node, column.Agent, StringComparison.Ordinal))
                {
                    continue;
                }
                if (column.Agents.Count > 0 &&
                    !column.Agents.Contains(span.Node, StringComparer.Ordinal))
                {
                    continue;
                }
                if (column.ExcludeAgents.Contains(span.Node, StringComparer.Ordinal))
                {
                    continue;
                }
                var reads = span.Reads.Reverse().ToArray();
                IEnumerable<(ArtifactRef Ref, bool IsWrite)> pairs = column.Direction switch
                {
                    TraceColumnDirection.Write => span.WriteRefs.Select(reference => (reference, true)),
                    TraceColumnDirection.Read => reads.Select(reference => (reference, false)),
                    _ => reads.Select(reference => (reference, false))
                        .Concat(span.WriteRefs.Select(reference => (reference, true))),
                };
                foreach (var (reference, isWrite) in pairs)
                {
                    if (column.EventArtifact &&
                        (string.IsNullOrEmpty(span.EventArtifactId) ||
                         !string.Equals(reference.Id, span.EventArtifactId, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                    if (column.Type is not null && !TypeMatches(reference.Type, column.Type))
                    {
                        continue;
                    }
                    if (reference.OpType == "delete")
                    {
                        continue;
                    }
                    if (column.OpTypes is { Count: > 0 } opTypes &&
                        !opTypes.Contains(reference.OpType, StringComparer.Ordinal))
                    {
                        continue;
                    }
                    if ((isWrite && string.IsNullOrWhiteSpace(reference.Data)) ||
                        string.IsNullOrWhiteSpace(reference.Data))
                    {
                        continue;
                    }
                    if (seen.Add((reference.Id, reference.Version, reference.Data)))
                    {
                        candidates.Add(reference);
                    }
                }
            }
        }
        if (candidates.Count == 0)
        {
            return column.Default;
        }
        var index = column.Index < 0 ? candidates.Count + column.Index : column.Index;
        if (index < 0 || index >= candidates.Count)
        {
            return column.Default;
        }
        var value = ReadField(candidates[index].Data, column.Field);
        return Display(value) ?? column.Default;
    }

    private static IReadOnlyList<RunTrace> ResolveTraces(
        TraceColumn column,
        RunTrace trace,
        IReadOnlyList<RunTrace> allTraces)
    {
        if (column.Scope == TraceColumnScope.Session && !string.IsNullOrEmpty(trace.SessionId))
        {
            return allTraces
                .Where(candidate => string.Equals(candidate.SessionId, trace.SessionId, StringComparison.Ordinal) &&
                                    candidate.StartedAt <= trace.StartedAt)
                .OrderBy(candidate => candidate.StartedAt)
                .ToArray();
        }
        if (column.Scope == TraceColumnScope.RelatedRun)
        {
            var follow = column.Follow == TraceColumnFollow.None
                ? TraceColumnFollow.ResumedQuestion
                : column.Follow;
            if (follow == TraceColumnFollow.ResumedQuestion && trace.ResumedQuestionIds.Count > 0)
            {
                var related = allTraces.FirstOrDefault(candidate =>
                    candidate.Id != trace.Id &&
                    candidate.AskedQuestionIds.Any(id => trace.ResumedQuestionIds.Contains(id, StringComparer.Ordinal)));
                if (related is not null)
                {
                    return [related];
                }
            }
            else if (follow == TraceColumnFollow.AnsweredQuestion && trace.AskedQuestionIds.Count > 0)
            {
                var related = allTraces.LastOrDefault(candidate =>
                    candidate.Id != trace.Id &&
                    candidate.ResumedQuestionIds.Any(id => trace.AskedQuestionIds.Contains(id, StringComparer.Ordinal)));
                if (related is not null)
                {
                    return [related];
                }
            }
        }
        return [trace];
    }

    private static string ExtractTimeline(RunTrace trace, TraceColumn column, int maxSpansPerTrace)
    {
        return column.Field switch
        {
            "user_message" => FindText(trace, externalReads: true, maxSpansPerTrace) ?? column.Default,
            "assistant_message" => FindText(trace, externalReads: false, maxSpansPerTrace) ?? column.Default,
            "hitl_question" => FindQuestion(trace, maxSpansPerTrace) ?? column.Default,
            "hitl_answer" => FindAnswer(trace, maxSpansPerTrace) ?? column.Default,
            _ => column.Default,
        };
    }

    private static IEnumerable<NodeSpan> ScannedSpans(RunTrace trace, int maxSpansPerTrace) =>
        maxSpansPerTrace > 0 ? trace.Spans.Take(maxSpansPerTrace) : trace.Spans;

    private static string? FindText(RunTrace trace, bool externalReads, int maxSpansPerTrace)
    {
        var spans = ScannedSpans(trace, maxSpansPerTrace).ToArray();
        var written = spans.SelectMany(span => span.WriteRefs.Select(reference => reference.Id)
                .Concat(span.Writes))
            .ToHashSet(StringComparer.Ordinal);
        var refs = externalReads
            ? spans.SelectMany(span => span.Reads)
                .Where(reference => !written.Contains(reference.Id) &&
                                    !reference.Id.StartsWith("pendingquestion:", StringComparison.OrdinalIgnoreCase))
            : spans.SelectMany(span => span.WriteRefs)
                .Where(reference => !reference.Id.StartsWith("pendingquestion:", StringComparison.OrdinalIgnoreCase) &&
                                    !reference.Id.StartsWith("human:", StringComparison.OrdinalIgnoreCase));
        foreach (var reference in refs)
        {
            var data = UiTraceProjection.ParseObject(reference.Data);
            if (data is { } payload)
            {
                foreach (var key in new[] { "text", "message", "content", "answer", "value" })
                {
                    if (payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        return value.GetString();
                    }
                }
            }
        }
        return null;
    }

    private static string? FindQuestion(RunTrace trace, int maxSpansPerTrace)
    {
        var questionType = ArtifactTypes.IdOf(typeof(PendingQuestion));
        var questions = new List<string>();
        foreach (var span in ScannedSpans(trace, maxSpansPerTrace))
        {
            foreach (var reference in span.WriteRefs.Concat(span.Reads))
            {
                if (reference.Type != questionType &&
                    !reference.Id.StartsWith("pendingquestion:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var data = UiTraceProjection.ParseObject(reference.Data);
                if (data is { } payload && payload.TryGetProperty("question", out var question) &&
                    question.ValueKind == JsonValueKind.String)
                {
                    var text = question.GetString() ?? "";
                    if (text.Length > 0 && !questions.Contains(text, StringComparer.Ordinal))
                    {
                        questions.Add(text);
                    }
                }
            }
        }
        return questions.Count > 0 ? string.Join("; ", questions) : null;
    }

    private static string? FindAnswer(RunTrace trace, int maxSpansPerTrace)
    {
        foreach (var span in ScannedSpans(trace, maxSpansPerTrace))
        {
            foreach (var reference in span.WriteRefs.Concat(span.Reads))
            {
                var data = UiTraceProjection.ParseObject(reference.Data);
                if (reference.Id.StartsWith("human:", StringComparison.Ordinal) && data is { } human)
                {
                    return AnswerText(human);
                }
                if (data is { } payload && payload.TryGetProperty("resolution", out var resolution) &&
                    resolution.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
                {
                    return resolution.ValueKind == JsonValueKind.String
                        ? resolution.GetString()
                        : DisplayObject(resolution);
                }
            }
        }
        return null;
    }

    private static string? AnswerText(JsonElement data)
    {
        if (data.TryGetProperty("approved", out var approved) &&
            approved.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return approved.GetBoolean() ? "yes" : "no";
        }
        foreach (var key in new[] { "text", "answer", "value", "note" })
        {
            if (data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString();
            }
        }
        return data.GetRawText();
    }

    private static bool TypeMatches(string typeId, string wanted)
    {
        if (string.Equals(typeId, wanted, StringComparison.Ordinal))
        {
            return true;
        }
        var shortType = UiTraceProjection.ShortType(typeId);
        var shortWanted = UiTraceProjection.ShortType(wanted);
        return string.Equals(shortType, shortWanted, StringComparison.Ordinal);
    }

    private static JsonElement? ReadField(string? data, string field)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(data);
            JsonElement? current = document.RootElement.Clone();
            if (string.IsNullOrWhiteSpace(field))
            {
                return current;
            }
            foreach (var part in field.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current is not { } value)
                {
                    return null;
                }
                if (value.ValueKind == JsonValueKind.Object)
                {
                    current = value.TryGetProperty(part, out var property) ? property.Clone() : null;
                }
                else if (value.ValueKind == JsonValueKind.Array)
                {
                    if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                    {
                        var array = value.EnumerateArray().ToArray();
                        var normalized = index < 0 ? array.Length + index : index;
                        current = normalized >= 0 && normalized < array.Length ? array[normalized] : null;
                    }
                    else if (value.GetArrayLength() > 0 &&
                             value[0].ValueKind == JsonValueKind.Object &&
                             value[0].TryGetProperty(part, out var nested))
                    {
                        current = nested.Clone();
                    }
                    else
                    {
                        current = null;
                    }
                }
                else
                {
                    return null;
                }
            }
            return current;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Display(JsonElement? value)
    {
        if (value is not { } element)
        {
            return null;
        }
        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.GetArrayLength() == 0 ? null : element.GetRawText();
        }
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.Object => DisplayObject(element),
            _ => element.GetRawText(),
        };
    }

    private static string DisplayObject(JsonElement element)
    {
        foreach (var key in new[] { "answer", "comment", "text", "value" })
        {
            if (element.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString()!;
            }
        }
        if (element.TryGetProperty("approved", out var approved) &&
            approved.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return approved.GetBoolean() ? "yes" : "no";
        }
        return element.GetRawText();
    }
}
