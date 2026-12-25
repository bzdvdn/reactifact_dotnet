using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

internal sealed partial class UiTraceService
{

    private static SessionState CollectSessionState(IReadOnlyList<RunTrace> traces)
    {
        var state = new SessionState();
        var questionType = ArtifactTypes.IdOf(typeof(PendingQuestion));
        foreach (var trace in traces)
        {
            foreach (var span in trace.Spans)
            {
                var refs = span.WriteRefs.Concat(span.Reads).ToArray();
                foreach (var reference in refs)
                {
                    var id = reference.Id;
                    var isQuestion = reference.Type == questionType ||
                                     id.StartsWith("pendingquestion:", StringComparison.OrdinalIgnoreCase);
                    if (!isQuestion)
                    {
                        var parsed = UiTraceProjection.ParseObject(reference.Data);
                        if (parsed is { } candidate &&
                            candidate.TryGetProperty("question", out var questionProperty) &&
                            questionProperty.ValueKind == JsonValueKind.String &&
                            (candidate.TryGetProperty("status", out _) || candidate.TryGetProperty("resolution", out _) ||
                             candidate.TryGetProperty("answered", out _)))
                        {
                            isQuestion = true;
                        }
                    }
                    if (isQuestion)
                    {
                        MergeQuestion(state, trace, span, reference);
                    }
                    if (id.StartsWith("human:", StringComparison.Ordinal))
                    {
                        MergeHumanAnswer(state, trace, reference);
                    }
                }
            }
            foreach (var id in trace.AskedQuestionIds)
            {
                if (!state.Questions.ContainsKey(id))
                {
                    var question = new QuestionState { Id = id };
                    question.AskedRunId = trace.Id;
                    question.AskedAt = trace.StartedAt;
                    question.SessionId = trace.SessionId;
                    question.Scope = trace.Scope;
                    state.Questions[id] = question;
                }
            }
            foreach (var id in trace.ResumedQuestionIds.Concat(
                         string.IsNullOrEmpty(trace.ResumedQuestionId) ? [] : [trace.ResumedQuestionId]))
            {
                if (!state.Questions.TryGetValue(id, out var question))
                {
                    question = new QuestionState { Id = id };
                    state.Questions[id] = question;
                }
                if (question.SessionId.Length == 0)
                {
                    question.SessionId = trace.SessionId;
                }
                if (question.Scope.Length == 0)
                {
                    question.Scope = trace.Scope;
                }
                if (question.Answered && question.AnsweredRunId.Length == 0)
                {
                    question.AnsweredRunId = trace.Id;
                }
            }
        }
        return state;
    }

    private static void MergeQuestion(SessionState state, RunTrace trace, NodeSpan span, ArtifactRef reference)
    {
        if (!state.Questions.TryGetValue(reference.Id, out var question))
        {
            question = new QuestionState { Id = reference.Id };
            state.Questions[reference.Id] = question;
        }
        if (reference.Version < question.Version)
        {
            return;
        }
        question.Version = reference.Version;
        if (question.AskedRunId.Length == 0)
        {
            question.AskedRunId = trace.Id;
        }
        if (question.AskedAt is null)
        {
            question.AskedAt = trace.StartedAt;
        }
        if (question.AskedAgent.Length == 0)
        {
            question.AskedAgent = span.Node;
        }
        if (question.SessionId.Length == 0)
        {
            question.SessionId = trace.SessionId;
        }
        if (question.Scope.Length == 0)
        {
            question.Scope = trace.Scope;
        }
        var data = UiTraceProjection.ParseObject(reference.Data);
        if (data is not { } payload)
        {
            return;
        }
        if (payload.TryGetProperty("question", out var text) && text.ValueKind == JsonValueKind.String)
        {
            question.Question = text.GetString() ?? "";
        }
        if (payload.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String)
        {
            question.Kind = kind.GetString() ?? "question";
        }
        if (payload.TryGetProperty("notes", out var notes) && notes.ValueKind is not JsonValueKind.Null)
        {
            question.Notes = notes.Clone();
        }
        if (payload.TryGetProperty("resolution_schema", out var schema) && schema.ValueKind is not JsonValueKind.Null)
        {
            question.ResolutionSchema = schema.Clone();
        }
        if (payload.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String)
        {
            var statusText = status.GetString() ?? "";
            if (statusText is "resolved" or "answered")
            {
                question.Answered = true;
            }
        }
        if (payload.TryGetProperty("answered", out var answered) && answered.ValueKind == JsonValueKind.True)
        {
            question.Answered = true;
        }
        if (payload.TryGetProperty("resolution", out var resolution) && resolution.ValueKind is not JsonValueKind.Null)
        {
            question.Answered = true;
            question.ResolutionData = resolution.Clone();
        }
        if (payload.TryGetProperty("resolved_at", out var resolvedAt) && resolvedAt.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(resolvedAt.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsedAt))
        {
            question.ResolvedAt = parsedAt;
        }
        if (span.WriteRefs.Contains(reference) && question.Answered && question.AnsweredRunId.Length == 0)
        {
            question.AnsweredRunId = trace.Id;
        }
    }

    private static void MergeHumanAnswer(SessionState state, RunTrace trace, ArtifactRef reference)
    {
        var questionId = reference.Id["human:".Length..];
        var payload = UiTraceProjection.ParseObject(reference.Data);
        var text = AnswerText(payload, reference.Data);
        var answer = new Dictionary<string, object?>
        {
            ["artifact_id"] = reference.Id,
            ["question_id"] = questionId,
            ["version"] = reference.Version,
            ["data_type"] = reference.Type.Length > 0 ? reference.Type : "answer",
            ["text"] = text,
            ["data"] = payload?.Clone(),
            ["run_id"] = trace.Id,
        };
        state.Answers[reference.Id] = answer;
        state.AnswerByQuestion[questionId] = answer;
        if (!state.Questions.TryGetValue(questionId, out var question))
        {
            question = new QuestionState { Id = questionId };
            state.Questions[questionId] = question;
        }
        if (question.SessionId.Length == 0)
        {
            question.SessionId = trace.SessionId;
        }
        if (question.Scope.Length == 0)
        {
            question.Scope = trace.Scope;
        }
        if (question.AnsweredRunId.Length == 0)
        {
            question.AnsweredRunId = trace.Id;
        }
        question.Answered = true;
        question.AnswerArtifactId = reference.Id;
        question.ResolvedAt ??= trace.StartedAt;
        if (question.ResolutionData is null && payload is not null)
        {
            question.ResolutionData = payload.Value.Clone();
        }
    }

    private static string AnswerText(JsonElement? payload, string? fallback)
    {
        if (payload is { } data)
        {
            if (data.TryGetProperty("approved", out var approved) &&
                approved.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return approved.GetBoolean() ? "yes" : "no";
            }
            foreach (var key in new[] { "text", "answer", "value", "note", "resolution" })
            {
                if (data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrEmpty(value.GetString()))
                {
                    return value.GetString()!;
                }
            }
            return data.ValueKind == JsonValueKind.Object ? data.GetRawText() : fallback ?? "";
        }
        return fallback ?? "";
    }

    private static string ResolutionText(object? value)
    {
        if (value is JsonElement element)
        {
            return AnswerText(element, "");
        }
        if (value is string text)
        {
            return text;
        }
        return value is null ? "" : JsonSerializer.Serialize(value, JsonDefaults.Options);
    }

    private Dictionary<string, object?> QuestionUi(QuestionState question, string? role) => new()
    {
        ["id"] = question.Id,
        ["artifact_id"] = question.Id,
        ["version"] = question.Version,
        ["question"] = question.Question,
        ["kind"] = question.Kind,
        ["notes"] = question.Notes,
        ["answered"] = question.Answered,
        ["status"] = question.Answered ? "answered" : "waiting",
        ["resolution"] = ResolutionText(question.ResolutionData),
        ["resolution_data"] = question.ResolutionData,
        ["resolution_schema"] = question.ResolutionSchema,
        ["resolved_at"] = question.ResolvedAt,
        ["asked_at"] = question.AskedAt,
        ["asked_in_run_id"] = question.AskedRunId,
        ["answered_in_run_id"] = question.AnsweredRunId,
        ["asked_agent"] = question.AskedAgent,
        ["answer_artifact_id"] = question.AnswerArtifactId,
        ["session_id"] = question.SessionId,
        ["scope"] = question.Scope,
        ["role"] = role,
    };

    private Dictionary<string, object?> HitlRow(QuestionState question)
    {
        double? wait = null;
        if (question.Answered && question.AskedAt is { } asked)
        {
            var answeredAt = question.ResolvedAt ?? asked;
            wait = Math.Max(0, (answeredAt - asked).TotalMilliseconds);
        }
        var row = QuestionUi(question, null);
        row["wait_ms"] = wait;
        row["requested_by"] = "";
        row["requested_channel"] = "";
        row["answered_by"] = "";
        row["answer_channel"] = "";
        row["answered_at"] = question.Answered ? question.ResolvedAt : null;
        row["updated_at"] = question.ResolvedAt ?? question.AskedAt;
        row["expires_at"] = null;
        return row;
    }

    private static double? AverageWait(IEnumerable<Dictionary<string, object?>> rows)
    {
        var waits = rows.Where(row => row["answered"] is true && row["wait_ms"] is double)
            .Select(row => (double)row["wait_ms"]!).ToArray();
        return waits.Length == 0 ? null : waits.Average();
    }

    private static IEnumerable<Dictionary<string, object?>> SortHitl(
        IEnumerable<Dictionary<string, object?>> rows,
        string sort,
        string order)
    {
        var desc = !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase);
        Func<Dictionary<string, object?>, IComparable> key = sort switch
        {
            "status" => row => UiTraceProjection.Text(row["status"]),
            "question" => row => UiTraceProjection.Text(row["question"]),
            "session_id" => row => UiTraceProjection.Text(row["session_id"]),
            "wait_ms" => row => row["wait_ms"] as double? ?? double.MaxValue,
            "answered_at" => row => row["answered_at"] is DateTimeOffset value ? value : DateTimeOffset.MinValue,
            _ => row => row["asked_at"] is DateTimeOffset value ? value : DateTimeOffset.MinValue,
        };
        return desc ? rows.OrderByDescending(key) : rows.OrderBy(key);
    }

    private static string Haystack(Dictionary<string, object?> row) =>
        string.Join(' ', row.Values.Select(value => value is null ? "" : value.ToString()));

    private static string ToText(JsonElement? data, string fallback = "")
    {
        if (data is not { } payload)
        {
            return fallback;
        }
        if (payload.ValueKind == JsonValueKind.String)
        {
            return payload.GetString() ?? fallback;
        }
        foreach (var key in new[] { "text", "answer", "value", "content", "message" })
        {
            if (payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString() ?? fallback;
            }
        }
        return fallback;
    }

}
