using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

internal sealed partial class UiTraceService
{
    private Dictionary<string, object?> BuildTimelineRun(RunTrace trace, SessionState state)
    {
        var askedIds = trace.AskedQuestionIds.Concat(trace.Spans.SelectMany(span => span.WriteRefs)
                .Where(IsQuestionRef).Select(reference => reference.Id))
            .Distinct(StringComparer.Ordinal).ToArray();
        var resumedIds = trace.ResumedQuestionIds.Concat(
                string.IsNullOrEmpty(trace.ResumedQuestionId) ? [] : [trace.ResumedQuestionId])
            .Concat(trace.Spans.SelectMany(span => span.WriteRefs)
                .Where(reference => reference.Id.StartsWith("human:", StringComparison.Ordinal))
                .Select(reference => reference.Id["human:".Length..]))
            .Distinct(StringComparer.Ordinal).ToArray();
        var questions = new List<Dictionary<string, object?>>();
        foreach (var id in askedIds.Concat(resumedIds).Distinct(StringComparer.Ordinal))
        {
            if (!state.Questions.TryGetValue(id, out var question))
            {
                continue;
            }
            var role = resumedIds.Contains(id, StringComparer.Ordinal) ? "resumed" : "asked";
            var item = QuestionUi(question, role);
            if (role == "resumed" && question.Answered)
            {
                item["answered_in_run_id"] = trace.Id;
            }
            questions.Add(item);
        }
        var answers = new List<Dictionary<string, object?>>();
        foreach (var span in trace.Spans)
        {
            foreach (var reference in span.WriteRefs.Where(reference =>
                         reference.Id.StartsWith("human:", StringComparison.Ordinal)))
            {
                var questionId = reference.Id["human:".Length..];
                if (state.Answers.TryGetValue(reference.Id, out var answer))
                {
                    answers.Add(new Dictionary<string, object?>(answer));
                }
                else if (state.AnswerByQuestion.TryGetValue(questionId, out var byQuestion))
                {
                    answers.Add(new Dictionary<string, object?>(byQuestion));
                }
            }
        }
        var writes = trace.Spans.SelectMany(span => span.WriteRefs.Count > 0
            ? span.WriteRefs
            : span.Writes.Select(id => new ArtifactRef(id, "")))
            .Select(reference => UiTraceProjection.Artifact(reference, "write")).ToArray();
        var assistant = new List<Dictionary<string, object?>>();
        foreach (var span in trace.Spans)
        {
            foreach (var reference in span.WriteRefs)
            {
                if (IsQuestionRef(reference) || reference.Id.StartsWith("human:", StringComparison.Ordinal))
                {
                    continue;
                }
                var data = UiTraceProjection.ParseObject(reference.Data);
                var text = ToText(data);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    assistant.Add(new Dictionary<string, object?>
                    {
                        ["text"] = text,
                        ["artifact_id"] = reference.Id,
                    });
                }
            }
        }
        return new Dictionary<string, object?>
        {
            ["run_id"] = trace.Id,
            ["id"] = trace.Id,
            ["outcome"] = UiTraceProjection.Outcome(trace.Outcome),
            ["branch"] = trace.Branch,
            ["started_at"] = trace.StartedAt,
            ["duration_ms"] = trace.DurationMs,
            ["resumed_question_id"] = trace.ResumedQuestionId,
            ["resumed_question_ids"] = resumedIds,
            ["asked_question_ids"] = askedIds,
            ["user_messages"] = Array.Empty<object>(),
            ["questions"] = questions.ToArray(),
            ["answers"] = answers.ToArray(),
            ["assistant_messages"] = assistant.ToArray(),
            ["writes"] = writes,
            ["reads"] = trace.Spans.SelectMany(span => span.Reads)
                .Select(reference => UiTraceProjection.Artifact(reference, "read")).ToArray(),
            ["relations"] = trace.Spans.SelectMany(span => span.Relations).ToArray(),
            ["spans"] = trace.Spans.Select(span => new Dictionary<string, object?>
            {
                ["agent"] = span.Node,
                ["human_bridge"] = span.Node.Contains(":human:", StringComparison.Ordinal),
                ["event_type"] = span.Trigger is null ? "" : UiTraceProjection.Snake(span.Trigger.Type.ToString()),
                ["event_artifact_type"] = UiTraceProjection.ShortType(span.EventArtifactType ?? span.Trigger?.ArtifactType),
                ["error"] = span.Error,
                ["latency_ms"] = span.DurationMs,
                ["llm_calls"] = trace.LlmCalls.Count(call => MatchesSpan(call.Node, call.Generation, span)),
                ["tools"] = trace.ToolCalls.Count(call => MatchesSpan(call.Node, call.Generation, span)),
                ["operations"] = 0,
                ["writes"] = span.WriteRefs.Count > 0 ? span.WriteRefs.Count : span.Writes.Count,
                ["reads"] = span.Reads.Count,
            }).ToArray(),
        };
    }

    private static bool IsQuestionRef(ArtifactRef reference) =>
        reference.Type == ArtifactTypes.IdOf(typeof(PendingQuestion)) ||
        reference.Id.StartsWith("pendingquestion:", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesSpan(string? node, int? generation, NodeSpan span) =>
        string.Equals(node, span.Node, StringComparison.Ordinal) &&
        (generation is null || generation == span.Generation);

    private static Dictionary<string, object?> Occurrence(string role, string opType, int version, string agent) => new()
    {
        ["role"] = role,
        ["op_type"] = opType,
        ["version"] = version,
        ["agent"] = agent,
    };

    private static Dictionary<string, double> Metrics(RunTrace trace)
    {
        var prompt = trace.LlmCalls.Sum(call => call.PromptTokens ?? 0);
        var completion = trace.LlmCalls.Sum(call => call.CompletionTokens ?? 0);
        return new Dictionary<string, double>
        {
            ["duration_ms"] = trace.DurationMs,
            ["total_tokens"] = prompt + completion,
            ["prompt_tokens"] = prompt,
            ["completion_tokens"] = completion,
            ["spans"] = trace.Spans.Count,
            ["llm_calls"] = trace.LlmCalls.Count,
            ["tool_calls"] = trace.ToolCalls.Count,
            ["errors"] = trace.Errors,
            ["max_span_ms"] = trace.Spans.Count == 0 ? 0 : trace.Spans.Max(span => span.DurationMs),
        };
    }

    private static Dictionary<string, (int Count, double Ms, int Errors)> AgentMetrics(RunTrace trace) =>
        trace.Spans.GroupBy(span => span.Node, StringComparer.Ordinal).ToDictionary(
            group => group.Key,
            group => (group.Count(), group.Sum(span => span.DurationMs), group.Count(span => !span.Succeeded)));

    private static Dictionary<string, (string Type, int Version)> ArtifactVersions(RunTrace trace)
    {
        var map = new Dictionary<string, (string Type, int Version)>(StringComparer.Ordinal);
        foreach (var span in trace.Spans)
        {
            foreach (var reference in span.WriteRefs)
            {
                map[reference.Id] = (reference.Type, reference.Version);
            }
        }
        return map;
    }

    private static Dictionary<string, object?> ArtifactChange(string id, (string Type, int Version) value) => new()
    {
        ["artifact_id"] = id,
        ["data_type"] = value.Type,
        ["version"] = value.Version,
    };

    private static string SequenceMermaid(RunTrace trace, IReadOnlyList<NodeSpan> spans)
    {
        static string Id(string value) => "n" + new string(value.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var builder = new StringBuilder("flowchart LR\n");
        var previous = "";
        foreach (var span in spans)
        {
            var id = Id(span.Node + "_" + span.Generation + "_" + span.Index);
            var label = $"{span.Node} {span.DurationMs:F1}ms".Replace("\"", "'", StringComparison.Ordinal);
            builder.Append("  ").Append(id).Append("[\"").Append(label).AppendLine("\"]");
            if (previous.Length > 0)
            {
                builder.Append("  ").Append(previous).Append(" --> ").AppendLine(id);
            }
            previous = id;
        }
        if (spans.Count == 0)
        {
            builder.AppendLine("  empty[\"no spans\"]");
        }
        _ = trace;
        return builder.ToString();
    }

    private static string ProvenanceMermaid(RunTrace trace, IReadOnlyList<NodeSpan> spans)
    {
        static string Id(string value) => "a" + new string(value.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var builder = new StringBuilder("flowchart LR\n");
        var nodes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var span in spans)
        {
            foreach (var reference in span.Reads.Concat(span.WriteRefs))
            {
                nodes.TryAdd(reference.Id, reference.Type);
            }
            foreach (var relation in span.Relations)
            {
                if (relation.SourceId.Length > 0)
                {
                    nodes.TryAdd(relation.SourceId, relation.SourceType);
                }
                if (relation.TargetId.Length > 0)
                {
                    nodes.TryAdd(relation.TargetId, relation.TargetType);
                }
            }
        }
        foreach (var pair in nodes.Take(120))
        {
            var type = string.IsNullOrEmpty(pair.Value) ? "artifact" : pair.Value;
            var shortId = pair.Key.Length > 24 ? pair.Key[..24] + "…" : pair.Key;
            var label = (shortId + "\\n[" + type + "]").Replace("\"", "'", StringComparison.Ordinal);
            builder.Append("  ").Append(Id(pair.Key)).Append("[\"").Append(label).AppendLine("\"]");
        }
        foreach (var span in spans)
        {
            foreach (var relation in span.Relations.Take(240))
            {
                builder.Append("  ").Append(Id(relation.SourceId)).Append(" -->|")
                    .Append(relation.Relation.Replace("|", "/", StringComparison.Ordinal)).Append("| ")
                    .AppendLine(Id(relation.TargetId));
            }
        }
        if (nodes.Count == 0)
        {
            builder.AppendLine("  empty[\"no artifacts\"]");
        }
        _ = trace;
        return builder.ToString();
    }
}
