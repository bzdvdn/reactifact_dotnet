using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

internal sealed partial class UiTraceService
{
    public async Task<IReadOnlyList<RunTrace>> AllTracesAsync(CancellationToken cancellationToken = default)
    {
        await _readGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var byId = new Dictionary<string, RunTrace>(StringComparer.Ordinal);
            IEnumerable<RunTrace> source;
            if (_query is not null && TraceAccessScope.OwnerId is { } owner)
            {
                var page = await _query.QueryAsync(new TraceQuery
                {
                    OwnerId = owner,
                    IncludeUnowned = true,
                    Limit = int.MaxValue,
                    NewestFirst = false,
                }, cancellationToken).ConfigureAwait(false);
                source = page.Items;
            }
            else
            {
                source = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var trace in source)
            {
                if (!_deleted.ContainsKey(trace.Id) && TraceAccessScope.CanSee(trace))
                {
                    byId[trace.Id] = trace;
                }
            }
            return byId.Values.ToArray();
        }
        finally
        {
            _readGate.Release();
        }
    }

    public async Task<RunTrace?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id) || _deleted.ContainsKey(id))
        {
            return null;
        }
        await _readGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var trace = await _store.GetAsync(id, cancellationToken).ConfigureAwait(false);
            return trace is not null && TraceAccessScope.CanSee(trace) ? trace : null;
        }
        finally
        {
            _readGate.Release();
        }
    }

    public async Task<object> ListTracesAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default)
    {
        var allTraces = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<RunTrace>();
        foreach (var trace in allTraces)
        {
            if (await MatchesAsync(trace, query, cancellationToken).ConfigureAwait(false))
            {
                items.Add(trace);
            }
        }
        var sort = query["sort"].FirstOrDefault() ?? "started_at";
        var order = query["order"].FirstOrDefault() ?? "desc";
        var limit = ClampInt(query["limit"], 25, 1, 200);
        var offset = Math.Max(0, ParseInt(query["offset"], 0));
        var ordered = SortTraces(items, sort, order).ToArray();
        var page = new List<Dictionary<string, object?>>();
        foreach (var trace in ordered.Skip(offset).Take(limit))
        {
            var summary = UiTraceProjection.Summary(
                trace, await AnnotationsAsync(trace.Id, cancellationToken).ConfigureAwait(false));
            summary["fields"] = UiTraceColumns.Extract(_columns, trace, allTraces, _readOptions.ColumnScanLimit);
            page.Add(summary);
        }
        var prompt = ordered.Sum(trace => trace.LlmCalls.Sum(call => call.PromptTokens ?? 0));
        var completion = ordered.Sum(trace => trace.LlmCalls.Sum(call => call.CompletionTokens ?? 0));
        var stats = new Dictionary<string, object?>
        {
            ["runs"] = ordered.Length,
            ["duration_ms"] = ordered.Sum(trace => trace.DurationMs),
            ["prompt_tokens"] = prompt,
            ["completion_tokens"] = completion,
            ["errors"] = ordered.Sum(trace => trace.Spans.Count(span => !span.Succeeded)),
        };
        return new Dictionary<string, object?>
        {
            ["items"] = page.ToArray(),
            ["total"] = ordered.Length,
            ["stats"] = stats,
        };
    }

    public async Task<Dictionary<string, object?>?> GetTraceAsync(
        string id,
        int? spanLimit,
        int spanOffset,
        CancellationToken cancellationToken = default)
    {
        var trace = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        if (trace is null)
        {
            return null;
        }
        var annotations = await AnnotationsAsync(id, cancellationToken).ConfigureAwait(false);
        var effectiveLimit = spanLimit is null || spanLimit < 0
            ? _readOptions.MaxDetailSpans
            : Math.Min(spanLimit.Value, _readOptions.MaxDetailSpans);
        var data = UiTraceProjection.Trace(trace, annotations, effectiveLimit, spanOffset);
        data["fields"] = UiTraceColumns.Extract(
            _columns, trace, await AllTracesAsync(cancellationToken).ConfigureAwait(false), _readOptions.ColumnScanLimit);
        return data;
    }

    public async Task<IReadOnlyList<RunTrace>> MatchingTracesAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default)
    {
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<RunTrace>();
        foreach (var trace in all)
        {
            if (await MatchesAsync(trace, query, cancellationToken).ConfigureAwait(false))
            {
                items.Add(trace);
            }
        }
        var sort = query["sort"].FirstOrDefault() ?? "started_at";
        var order = query["order"].FirstOrDefault() ?? "desc";
        return SortTraces(items, sort, order).ToArray();
    }

    public object ListColumns()
    {
        var items = _columns.Select(column => new Dictionary<string, object?> { ["label"] = column.Label }).ToArray();
        return new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = items.Length,
        };
    }

    public async Task<object> SessionsAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default)
    {
        var scope = query["scope"].FirstOrDefault();
        var q = query["q"].FirstOrDefault();
        var limit = ClampInt(query["limit"], 50, 1, 200);
        var offset = Math.Max(0, ParseInt(query["offset"], 0));
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var groups = all
            .Where(trace => string.IsNullOrEmpty(scope) || string.Equals(trace.Scope, scope, StringComparison.Ordinal))
            .Where(trace => !string.IsNullOrEmpty(trace.SessionId))
            .Where(trace => string.IsNullOrWhiteSpace(q) ||
                            trace.SessionId.Contains(q, StringComparison.OrdinalIgnoreCase))
            .GroupBy(trace => trace.SessionId, StringComparer.Ordinal)
            .Select(group =>
            {
                var runs = group.OrderByDescending(trace => trace.StartedAt)
                    .Take(_readOptions.MaxSessionRuns).ToArray();
                return new Dictionary<string, object?>
                {
                    ["session_id"] = group.Key,
                    ["runs"] = runs.Length,
                    ["duration_ms"] = runs.Sum(trace => trace.DurationMs),
                    ["prompt_tokens"] = runs.Sum(trace => trace.LlmCalls.Sum(call => call.PromptTokens ?? 0)),
                    ["completion_tokens"] = runs.Sum(trace => trace.LlmCalls.Sum(call => call.CompletionTokens ?? 0)),
                    ["first_at"] = runs.Min(trace => trace.StartedAt),
                    ["last_at"] = runs.Max(trace => trace.StartedAt),
                };
            })
            .OrderByDescending(item => (DateTimeOffset)item["last_at"]!)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["items"] = groups.Skip(offset).Take(limit).ToArray(),
            ["total"] = groups.Length,
        };
    }

    public async Task<object?> TimelineAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        var all = await AllTracesAsync(cancellationToken).ConfigureAwait(false);
        var traces = all
            .Where(trace => string.Equals(trace.SessionId, sessionId, StringComparison.Ordinal))
            .OrderBy(trace => trace.StartedAt)
            .ToArray();
        if (traces.Length == 0)
        {
            return null;
        }
        var state = CollectSessionState(traces);
        var runItems = traces.Select(trace => BuildTimelineRun(trace, state)).ToArray();
        return new Dictionary<string, object?>
        {
            ["session_id"] = sessionId,
            ["total_runs"] = traces.Length,
            ["questions"] = state.Questions.Values.Select(question => QuestionUi(question, null)).ToArray(),
            ["answers"] = state.Answers.Values.ToArray(),
            ["runs"] = runItems,
            ["started_at"] = traces.Min(trace => trace.StartedAt),
            ["ended_at"] = traces.Max(trace => trace.StartedAt + TimeSpan.FromMilliseconds(trace.DurationMs)),
            ["duration_ms"] = traces.Sum(trace => trace.DurationMs),
        };
    }

    public async Task<object?> HitlAsync(
        IQueryCollection query,
        CancellationToken cancellationToken = default)
    {
        var scope = query["scope"].FirstOrDefault();
        var all = (await AllTracesAsync(cancellationToken).ConfigureAwait(false))
            .Where(trace => string.IsNullOrEmpty(scope) || string.Equals(trace.Scope, scope, StringComparison.Ordinal))
            .ToArray();
        var state = CollectSessionState(all);
        var allQuestions = state.Questions.Values.OrderBy(question => question.AskedAt).ToArray();
        var rows = allQuestions.Select(question => HitlRow(question)).ToArray();
        var stats = new Dictionary<string, object?>
        {
            ["total"] = rows.Length,
            ["waiting"] = rows.Count(row => UiTraceProjection.Text(row["status"]) == "waiting"),
            ["answered"] = rows.Count(row => UiTraceProjection.Text(row["status"]) == "answered"),
            ["expired"] = rows.Count(row => UiTraceProjection.Text(row["status"]) == "expired"),
            ["avg_wait_ms"] = AverageWait(rows),
            ["sessions"] = rows.Select(row => row["session_id"]?.ToString() ?? "")
                .Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Count(),
        };
        IEnumerable<Dictionary<string, object?>> filtered = rows;
        var session = query["session_id"].FirstOrDefault();
        if (!string.IsNullOrEmpty(session))
        {
            filtered = filtered.Where(row => string.Equals(row["session_id"]?.ToString(), session, StringComparison.Ordinal));
        }
        var status = query["status"].FirstOrDefault();
        if (!string.IsNullOrEmpty(status))
        {
            filtered = filtered.Where(row => string.Equals(row["status"]?.ToString(), status, StringComparison.Ordinal));
        }
        var kind = query["kind"].FirstOrDefault();
        if (!string.IsNullOrEmpty(kind))
        {
            filtered = filtered.Where(row => string.Equals(row["kind"]?.ToString(), kind, StringComparison.OrdinalIgnoreCase));
        }
        var agent = query["agent"].FirstOrDefault();
        if (!string.IsNullOrEmpty(agent))
        {
            filtered = filtered.Where(row =>
                (row["asked_agent"]?.ToString() ?? "").Contains(agent, StringComparison.OrdinalIgnoreCase));
        }
        var q = query["q"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(row =>
                Haystack(row).Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        var minWait = ParseDouble(query["min_wait_ms"]);
        if (minWait is not null)
        {
            filtered = filtered.Where(row =>
                (row["wait_ms"] as double? ?? 0) >= minWait.Value);
        }
        filtered = SortHitl(filtered, query["sort"].FirstOrDefault() ?? "asked_at",
            query["order"].FirstOrDefault() ?? "desc");
        var list = filtered.ToArray();
        var limit = ClampInt(query["limit"], 25, 1, 200);
        var offset = Math.Max(0, ParseInt(query["offset"], 0));
        return new Dictionary<string, object?>
        {
            ["items"] = list.Skip(offset).Take(limit).ToArray(),
            ["total"] = list.Length,
            ["stats"] = stats,
        };
    }

    public async Task<object> ArtifactRunsAsync(
        string artifactId,
        string? scope,
        int limit,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var hits = new List<Dictionary<string, object?>>();
        foreach (var trace in (await AllTracesAsync(cancellationToken).ConfigureAwait(false))
                     .Where(trace => string.IsNullOrEmpty(scope) ||
                                     string.Equals(trace.Scope, scope, StringComparison.Ordinal)))
        {
            var occurrences = new List<Dictionary<string, object?>>();
            foreach (var span in trace.Spans)
            {
                if (span.EventArtifactId == artifactId)
                {
                    occurrences.Add(Occurrence("trigger", "trigger", 0, span.Node));
                }
                foreach (var read in span.Reads.Where(reference => reference.Id == artifactId))
                {
                    occurrences.Add(Occurrence("read", read.OpType.Length > 0 ? read.OpType : "read",
                        read.Version, span.Node));
                }
                foreach (var write in span.WriteRefs.Where(reference => reference.Id == artifactId))
                {
                    occurrences.Add(Occurrence("write", write.OpType.Length > 0 ? write.OpType : "write",
                        write.Version, span.Node));
                }
                foreach (var relation in span.Relations)
                {
                    if (relation.SourceId == artifactId)
                    {
                        occurrences.Add(Occurrence("relation_source", relation.Relation, 0, span.Node));
                    }
                    if (relation.TargetId == artifactId)
                    {
                        occurrences.Add(Occurrence("relation_target", relation.Relation, 0, span.Node));
                    }
                }
            }
            if (occurrences.Count > 0)
            {
                hits.Add(new Dictionary<string, object?>
                {
                    ["id"] = trace.Id,
                    ["session_id"] = trace.SessionId,
                    ["outcome"] = UiTraceProjection.Outcome(trace.Outcome),
                    ["duration_ms"] = trace.DurationMs,
                    ["started_at"] = trace.StartedAt,
                    ["occurrences"] = occurrences,
                });
            }
        }
        return new Dictionary<string, object?>
        {
            ["items"] = hits.Skip(offset).Take(limit).ToArray(),
            ["total"] = hits.Count,
        };
    }

    public async Task<object?> CompareAsync(
        string leftId,
        string rightId,
        CancellationToken cancellationToken = default)
    {
        var left = await FindAsync(leftId, cancellationToken).ConfigureAwait(false);
        var right = await FindAsync(rightId, cancellationToken).ConfigureAwait(false);
        if (left is null || right is null)
        {
            return null;
        }
        var metrics = new[] { "duration_ms", "total_tokens", "prompt_tokens", "completion_tokens",
            "spans", "llm_calls", "tool_calls", "errors", "max_span_ms" };
        var leftMetrics = Metrics(left);
        var rightMetrics = Metrics(right);
        var summary = metrics.ToDictionary(
            key => key,
            key => (object?)new Dictionary<string, object?>
            {
                ["left"] = leftMetrics[key],
                ["right"] = rightMetrics[key],
                ["delta"] = rightMetrics[key] - leftMetrics[key],
            });
        var leftAgents = AgentMetrics(left);
        var rightAgents = AgentMetrics(right);
        var agents = leftAgents.Keys.Concat(rightAgents.Keys).Distinct(StringComparer.Ordinal).OrderBy(name => name)
            .Select(name =>
            {
                (int Count, double Ms, int Errors)? l =
                    leftAgents.TryGetValue(name, out var leftValue) ? leftValue : null;
                (int Count, double Ms, int Errors)? r =
                    rightAgents.TryGetValue(name, out var rightValue) ? rightValue : null;
                var status = l is null ? "added" : r is null ? "removed" :
                    l.Value.Count == r.Value.Count && Math.Abs(l.Value.Ms - r.Value.Ms) < 0.001 &&
                    l.Value.Errors == r.Value.Errors ? "same" : "changed";
                return new Dictionary<string, object?>
                {
                    ["agent"] = name,
                    ["status"] = status,
                    ["left_count"] = l?.Count ?? 0,
                    ["right_count"] = r?.Count ?? 0,
                    ["left_ms"] = l?.Ms ?? 0,
                    ["right_ms"] = r?.Ms ?? 0,
                    ["delta_ms"] = (r?.Ms ?? 0) - (l?.Ms ?? 0),
                    ["left_errors"] = l?.Errors ?? 0,
                    ["right_errors"] = r?.Errors ?? 0,
                };
            }).ToArray();
        var leftArtifacts = ArtifactVersions(left);
        var rightArtifacts = ArtifactVersions(right);
        var added = rightArtifacts.Where(pair => !leftArtifacts.ContainsKey(pair.Key))
            .Select(pair => ArtifactChange(pair.Key, pair.Value)).ToArray();
        var removed = leftArtifacts.Where(pair => !rightArtifacts.ContainsKey(pair.Key))
            .Select(pair => ArtifactChange(pair.Key, pair.Value)).ToArray();
        var changed = leftArtifacts.Where(pair => rightArtifacts.TryGetValue(pair.Key, out var rv) &&
                                                  (!string.Equals(pair.Value.Type, rv.Type, StringComparison.Ordinal) ||
                                                   pair.Value.Version != rv.Version))
            .Select(pair => new Dictionary<string, object?>
            {
                ["artifact_id"] = pair.Key,
                ["data_type"] = pair.Value.Type,
                ["left_version"] = pair.Value.Version,
                ["right_version"] = rightArtifacts[pair.Key].Version,
            }).ToArray();
        var changes = new List<Dictionary<string, object?>>();
        var count = Math.Min(left.LlmCalls.Count, right.LlmCalls.Count);
        for (var i = 0; i < count; i++)
        {
            var l = left.LlmCalls[i];
            var r = right.LlmCalls[i];
            if (!string.Equals(l.Response ?? "", r.Response ?? "", StringComparison.Ordinal))
            {
                changes.Add(new Dictionary<string, object?>
                {
                    ["index"] = i,
                    ["left_agent"] = l.Node ?? "",
                    ["right_agent"] = r.Node ?? "",
                    ["left_response"] = l.Response ?? "",
                    ["right_response"] = r.Response ?? "",
                });
            }
        }
        return new Dictionary<string, object?>
        {
            ["left"] = left.Id,
            ["right"] = right.Id,
            ["summary"] = summary,
            ["agents"] = agents,
            ["artifacts"] = new Dictionary<string, object?>
            {
                ["added"] = added,
                ["removed"] = removed,
                ["changed"] = changed,
            },
            ["llm_calls"] = new Dictionary<string, object?>
            {
                ["response_changes"] = changes,
            },
            ["fields_diff"] = new Dictionary<string, object?>(),
        };
    }

    public async Task<object?> ChildrenAsync(
        string traceId,
        int limit,
        int offset,
        CancellationToken cancellationToken = default)
    {
        if (await FindAsync(traceId, cancellationToken).ConfigureAwait(false) is null)
        {
            return null;
        }
        var items = (await AllTracesAsync(cancellationToken).ConfigureAwait(false))
            .Where(trace => string.Equals(trace.ParentRunId, traceId, StringComparison.Ordinal))
            .OrderBy(trace => trace.StartedAt)
            .ToArray();
        var page = new List<Dictionary<string, object?>>();
        foreach (var trace in items.Skip(offset).Take(limit))
        {
            var annotations = await AnnotationsAsync(trace.Id, cancellationToken).ConfigureAwait(false);
            page.Add(UiTraceProjection.Summary(trace, annotations));
        }
        return new Dictionary<string, object?>
        {
            ["items"] = page.ToArray(),
            ["total"] = items.Length,
        };
    }

    public async Task<object?> DiagramAsync(
        string traceId,
        bool sequence,
        CancellationToken cancellationToken = default)
    {
        var trace = await FindAsync(traceId, cancellationToken).ConfigureAwait(false);
        if (trace is null)
        {
            return null;
        }
        var spanLimit = _readOptions.MaxMermaidSpans;
        var spans = trace.Spans.Take(spanLimit).ToArray();
        var boundedTrace = trace with { Spans = spans };
        var hasRelations = spans.Any(span => span.Relations.Count > 0);
        var (provenance, graphTruncated) = TraceMermaid.TraceProvenanceGraph(
            boundedTrace,
            maxNodes: _readOptions.MaxMermaidNodes,
            maxEdges: _readOptions.MaxMermaidEdges,
            clickable: true);
        return new Dictionary<string, object?>
        {
            ["mermaid"] = sequence ? TraceMermaid.TraceToMermaid(boundedTrace) : "",
            ["provenance"] = provenance,
            ["truncated"] = trace.Spans.Count > spanLimit,
            ["graph_truncated"] = graphTruncated,
            ["has_relations"] = hasRelations,
            ["span_total"] = trace.Spans.Count,
            ["span_limit"] = spanLimit,
        };
    }

    private async Task<bool> MatchesAsync(
        RunTrace trace,
        IQueryCollection query,
        CancellationToken cancellationToken)
    {
        static bool Equal(string? value, string? expected) =>
            string.IsNullOrEmpty(expected) || string.Equals(value, expected, StringComparison.Ordinal);
        var session = query["session_id"].FirstOrDefault();
        if (!Equal(trace.SessionId, session))
        {
            return false;
        }
        var scope = query["scope"].FirstOrDefault();
        if (!Equal(trace.Scope, scope))
        {
            return false;
        }
        var outcome = query["outcome"].FirstOrDefault();
        if (!Equal(UiTraceProjection.Outcome(trace.Outcome), outcome))
        {
            return false;
        }
        var branch = query["branch"].FirstOrDefault();
        if (!Equal(trace.Branch, branch))
        {
            return false;
        }
        var parent = query["parent_run_id"].FirstOrDefault();
        if (!Equal(trace.ParentRunId, parent))
        {
            return false;
        }
        var errors = query["has_errors"].FirstOrDefault();
        if (bool.TryParse(errors, out var onlyErrors))
        {
            if (onlyErrors && !trace.Spans.Any(span => !span.Succeeded))
            {
                return false;
            }
            if (!onlyErrors && trace.Spans.Any(span => !span.Succeeded))
            {
                return false;
            }
        }
        var duration = trace.DurationMs;
        var minDuration = ParseDouble(query["min_duration_ms"]);
        if (minDuration is not null && duration < minDuration.Value)
        {
            return false;
        }
        var maxDuration = ParseDouble(query["max_duration_ms"]);
        if (maxDuration is not null && duration > maxDuration.Value)
        {
            return false;
        }
        var tokens = trace.LlmCalls.Sum(call => (call.PromptTokens ?? 0) + (call.CompletionTokens ?? 0));
        var minTokens = ParseDouble(query["min_tokens"]);
        if (minTokens is not null && tokens < minTokens.Value)
        {
            return false;
        }
        var maxTokens = ParseDouble(query["max_tokens"]);
        if (maxTokens is not null && tokens > maxTokens.Value)
        {
            return false;
        }
        var agent = query["agent"].FirstOrDefault();
        if (!string.IsNullOrEmpty(agent) &&
            !trace.Spans.Any(span => string.Equals(span.Node, agent, StringComparison.Ordinal)))
        {
            return false;
        }
        var tags = query["tag"].Where(value => !string.IsNullOrEmpty(value)).Select(value => value!).ToArray();
        if (tags.Length > 0)
        {
            var annotations = (await AnnotationsAsync(trace.Id, cancellationToken).ConfigureAwait(false))
                .Select(item => item["tag"]?.ToString() ?? "")
                .ToHashSet();
            var mode = query["tag_mode"].FirstOrDefault() ?? "any";
            if (mode == "all" ? !tags.All(annotations.Contains) : !tags.Any(annotations.Contains))
            {
                return false;
            }
        }
        var q = query["q"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(q) && !TraceHaystack(trace).Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    private static string TraceHaystack(RunTrace trace)
    {
        var builder = new StringBuilder();
        builder.Append(trace.Id).Append(' ').Append(trace.Flow).Append(' ')
            .Append(trace.SessionId).Append(' ').Append(trace.Scope).Append(' ')
            .Append(UiTraceProjection.Outcome(trace.Outcome));
        foreach (var span in trace.Spans)
        {
            builder.Append(' ').Append(span.Node).Append(' ').Append(span.Stage).Append(' ')
                .Append(span.Error).Append(' ').Append(span.EventArtifactType).Append(' ')
                .Append(span.EventArtifactId);
            foreach (var reference in span.Reads.Concat(span.WriteRefs))
            {
                builder.Append(' ').Append(reference.Type).Append(' ').Append(reference.Id).Append(' ')
                    .Append(reference.Data);
            }
        }
        foreach (var call in trace.LlmCalls)
        {
            builder.Append(' ').Append(call.Model).Append(' ').Append(call.Provider).Append(' ')
                .Append(call.Response).Append(' ').Append(call.Error);
            foreach (var message in call.Messages)
            {
                builder.Append(' ').Append(message.Content);
            }
        }
        foreach (var call in trace.ToolCalls)
        {
            builder.Append(' ').Append(call.Name).Append(' ').Append(call.Error);
        }
        return builder.ToString();
    }

    private static IEnumerable<RunTrace> SortTraces(IEnumerable<RunTrace> traces, string sort, bool desc)
    {
        Func<RunTrace, IComparable> key = sort switch
        {
            "duration_ms" => trace => trace.DurationMs,
            "tokens" => trace => trace.LlmCalls.Sum(call => (call.PromptTokens ?? 0) + (call.CompletionTokens ?? 0)),
            "spans" => trace => trace.Spans.Count,
            "errors" => trace => trace.Spans.Count(span => !span.Succeeded),
            "llm_calls" => trace => trace.LlmCalls.Count,
            "tool_calls" => trace => trace.ToolCalls.Count,
            "max_span_ms" => trace => trace.Spans.Count == 0 ? 0d : trace.Spans.Max(span => span.DurationMs),
            "outcome" => trace => UiTraceProjection.Outcome(trace.Outcome),
            "session_id" => trace => trace.SessionId,
            "scope" => trace => trace.Scope,
            _ => trace => trace.StartedAt,
        };
        return desc ? traces.OrderByDescending(key) : traces.OrderBy(key);
    }

    private static IEnumerable<RunTrace> SortTraces(IEnumerable<RunTrace> traces, string sort, string order) =>
        SortTraces(traces, sort, !string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase));

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static int ClampInt(string? value, int fallback, int min, int max) =>
        Math.Clamp(ParseInt(value, fallback), min, max);

    private static double? ParseDouble(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
}
