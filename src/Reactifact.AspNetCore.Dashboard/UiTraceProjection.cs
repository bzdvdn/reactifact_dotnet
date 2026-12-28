using System.Globalization;
using System.Text.Json;

namespace Reactifact.AspNetCore;

/// <summary>Projects core trace records into the Python-compatible dashboard JSON schema.</summary>
internal static class UiTraceProjection
{
    public static Dictionary<string, object?> Summary(
        RunTrace trace,
        IReadOnlyList<Dictionary<string, object?>>? annotations = null)
    {
        var prompt = trace.LlmCalls.Sum(call => call.PromptTokens ?? 0);
        var completion = trace.LlmCalls.Sum(call => call.CompletionTokens ?? 0);
        var errorCount = trace.Spans.Count(span => !span.Succeeded);
        var tags = annotations ?? [];
        var data = new Dictionary<string, object?>
        {
            ["id"] = trace.Id,
            ["flow"] = trace.Flow,
            ["outcome"] = Outcome(trace.Outcome),
            ["error_count"] = errorCount,
            ["session_id"] = trace.SessionId,
            ["scope"] = trace.Scope,
            ["parent_run_id"] = trace.ParentRunId,
            ["branch"] = trace.Branch,
            ["metadata"] = trace.Metadata,
            ["started_at"] = trace.StartedAt,
            ["duration_ms"] = trace.DurationMs,
            ["spans"] = trace.Spans.Count,
            ["llm_calls"] = trace.LlmCalls.Count,
            ["tool_calls"] = trace.ToolCalls.Count,
            ["errors"] = trace.Errors,
            ["prompt_tokens"] = prompt,
            ["completion_tokens"] = completion,
            ["total_tokens"] = prompt + completion,
            ["tags"] = tags,
            ["asked_question_ids"] = trace.AskedQuestionIds,
            ["resumed_question_ids"] = trace.ResumedQuestionIds,
            ["resumed_question_id"] = trace.ResumedQuestionId,
            ["fields"] = new Dictionary<string, object?>(),
            ["hash"] = trace.Hash,
        };
        return data;
    }

    public static Dictionary<string, object?> Trace(
        RunTrace trace,
        IReadOnlyList<Dictionary<string, object?>>? annotations,
        int? spanLimit = null,
        int spanOffset = 0)
    {
        var allSpans = trace.Spans;
        var offset = Math.Max(0, spanOffset);
        var spans = spanLimit is null || spanLimit < 0
            ? allSpans
            : allSpans.Skip(offset).Take(spanLimit.Value).ToArray();
        var mappedSpans = spans.Select(span => Span(trace, span)).ToArray();
        var data = Summary(trace, annotations);
        data["spans"] = mappedSpans;
        data["span_total"] = allSpans.Count;
        data["span_offset"] = spanLimit is null ? 0 : offset;
        data["has_more_spans"] = spanLimit is not null && offset + spans.Count < allSpans.Count;
        data["trace_truncated"] = trace.TraceTruncated;
        data["annotations"] = annotations ?? [];
        data["decisions"] = Array.Empty<object>();
        data["invocation_id"] = "";
        data["invocation_scope"] = "";
        data["idempotency_key"] = "";
        data["llm_calls"] = trace.LlmCalls.Select(call => LlmCall(call, null)).ToArray();
        data["operations"] = trace.Spans.SelectMany(span => span.Operations).Select(Operation).ToArray();
        return data;
    }

    public static Dictionary<string, object?> Span(RunTrace trace, NodeSpan span)
    {
        var toolCalls = trace.ToolCalls
            .Where(call => Matches(call.Node, call.Generation, span))
            .Select(call => Tool(call, span))
            .ToArray();
        var llmCalls = trace.LlmCalls
            .Where(call => Matches(call.Node, call.Generation, span))
            .Select(call => LlmCall(call, span))
            .ToArray();
        var writes = span.WriteRefs.Count > 0
            ? span.WriteRefs.Select(reference => Artifact(reference, "write")).ToArray()
            : span.Writes.Select(id => new Dictionary<string, object?>
            {
                ["artifact_id"] = id,
                ["data_type"] = "",
                ["version"] = 0,
                ["op_type"] = "write",
                ["data"] = null,
                ["full_data"] = null,
            }).ToArray();
        var reads = span.Reads.Select(reference => Artifact(reference, "read")).ToArray();
        var contract = span.Contract;
        var consumes = contract is not null
            ? contract.Consumes.Select(ShortType).Where(type => type.Length > 0)
                .Distinct(StringComparer.Ordinal).ToArray()
            : new[] { ShortType(span.EventArtifactType ?? span.Trigger?.ArtifactType) }
                .Where(type => type.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var produces = contract?.Produces is { Length: > 0 } output && output.Length > 0
            ? new[] { span.Node }
            : new[] { span.Node };
        var tools = toolCalls.Select(tool => tool["tool"]?.ToString() ?? "")
            .Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var data = new Dictionary<string, object?>
        {
            ["agent"] = span.Node,
            ["stage"] = span.Stage ?? "",
            ["event_type"] = span.Trigger is null ? "" : Snake(span.Trigger.Type.ToString()),
            ["event_artifact_type"] = ShortType(span.EventArtifactType ?? span.Trigger?.ArtifactType),
            ["event_artifact_id"] = span.EventArtifactId ?? span.Trigger?.ArtifactId ?? "",
            ["contract"] = new Dictionary<string, object?>
            {
                ["consumes"] = consumes,
                ["produces"] = produces,
                ["tools"] = contract?.Tools ?? tools,
                ["priority"] = contract?.Priority ?? span.Priority,
            },
            ["produces"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = span.Node,
                    ["operations"] = span.WriteRefs.Count + span.Relations.Count,
                    ["latency_ms"] = span.DurationMs,
                    ["started_at"] = span.StartedAt,
                },
            },
            ["tools"] = toolCalls,
            ["operations"] = span.Operations.Select(Operation).ToArray(),
            ["reads"] = reads,
            ["writes"] = writes,
            ["relations"] = span.Relations.Select(relation => new Dictionary<string, object?>
            {
                ["source_id"] = relation.SourceId,
                ["source_type"] = ShortType(relation.SourceType),
                ["relation"] = relation.Relation,
                ["target_id"] = relation.TargetId,
                ["target_type"] = ShortType(relation.TargetType),
            }).ToArray(),
            ["llm_calls"] = llmCalls,
            ["latency_ms"] = span.DurationMs,
            ["error"] = span.Error,
            ["started_at"] = span.StartedAt,
            ["human_bridge"] = span.Node.Contains(":human:", StringComparison.Ordinal),
            ["committed"] = span.Committed,
            ["succeeded"] = span.Succeeded,
            ["isolated"] = span.Isolated,
            ["generation"] = span.Generation,
            ["priority"] = span.Priority,
        };
        return data;
    }

    public static Dictionary<string, object?> Operation(TraceOperation operation) =>
        new(StringComparer.Ordinal)
        {
            ["id"] = operation.Id,
            ["parent_id"] = operation.ParentId,
            ["depth"] = operation.Depth,
            ["kind"] = operation.Kind,
            ["name"] = operation.Name,
            ["agent"] = operation.Agent,
            ["step"] = operation.Step,
            ["latency_ms"] = operation.LatencyMs,
            ["ok"] = operation.Ok,
            ["error"] = operation.Error,
            ["attributes"] = operation.Attributes,
            ["started_at"] = operation.StartedAt,
        };

    public static Dictionary<string, object?> LlmCall(LlmCallSpan call, NodeSpan? span)
    {
        var messages = call.Messages.Select(message => new Dictionary<string, object?>
        {
            ["role"] = message.Role,
            ["content"] = message.Content ?? "",
            ["name"] = message.Name,
            ["tool_call_id"] = message.ToolCallId,
        }).ToArray();
        return new Dictionary<string, object?>
        {
            ["agent"] = span?.Node ?? call.Node ?? "",
            ["step"] = span?.Node ?? call.Node ?? "",
            ["provider"] = call.Provider ?? "",
            ["model"] = call.Model ?? "",
            ["messages"] = messages,
            ["response"] = call.Response ?? "",
            ["reasoning"] = call.Reasoning ?? "",
            ["available_tools"] = call.AvailableTools,
            ["tool_calls"] = call.ToolCalls.Select(toolCall => new Dictionary<string, object?>
            {
                ["id"] = toolCall.Id,
                ["name"] = toolCall.Name,
                ["arguments"] = ParseOrString(toolCall.ArgumentsJson),
            }).ToArray(),
            ["parse_mode"] = "",
            ["temperature"] = null,
            ["max_tokens"] = null,
            ["prompt_hash"] = "",
            ["prompt_tokens"] = call.PromptTokens ?? 0,
            ["completion_tokens"] = call.CompletionTokens ?? 0,
            ["latency_ms"] = call.DurationMs,
            ["started_at"] = call.StartedAt,
            ["error"] = call.Error,
            ["ok"] = call.Succeeded,
        };
    }

    public static Dictionary<string, object?> Tool(ToolCallSpan call, NodeSpan? span) => new()
    {
        ["tool"] = call.Name,
        ["produce"] = span?.Node ?? call.Node ?? "",
        ["ok"] = call.Succeeded,
        ["latency_ms"] = call.DurationMs,
        ["chars"] = call.Output?.Length ?? 0,
        ["args"] = ParseOrString(call.Arguments),
        ["output"] = call.Output ?? "",
        ["error"] = call.Error,
        ["started_at"] = call.StartedAt,
        ["group"] = call.Group,
        ["destructive"] = call.Destructive,
        ["requires_approval"] = call.RequiresApproval,
    };

    public static Dictionary<string, object?> Artifact(ArtifactRef reference, string defaultOp) => new()
    {
        ["artifact_id"] = reference.Id,
        ["data_type"] = reference.Type,
        ["version"] = reference.Version,
        ["op_type"] = string.IsNullOrEmpty(reference.OpType) ? defaultOp : reference.OpType,
        ["data"] = reference.Data,
        ["full_data"] = reference.Data,
    };

    public static object? ParseOrString(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return json;
        }
    }

    public static JsonElement? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Outcome(RunOutcome outcome) => Snake(outcome.ToString());

    public static string ShortType(string? typeId)
    {
        if (string.IsNullOrEmpty(typeId))
        {
            return "";
        }
        var dot = typeId.LastIndexOf('.');
        return dot >= 0 ? typeId[(dot + 1)..] : typeId;
    }

    public static string Snake(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && (char.IsLower(value[i - 1]) ||
                              (i + 1 < value.Length && char.IsLower(value[i + 1]))))
                {
                    builder.Append('_');
                }
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }

    public static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static bool Matches(string? node, int? generation, NodeSpan span)
    {
        if (node is null)
        {
            return generation is null ? span.Index == 0 : generation == span.Generation;
        }
        return string.Equals(node, span.Node, StringComparison.Ordinal) &&
               (generation is null || generation == span.Generation);
    }
}
