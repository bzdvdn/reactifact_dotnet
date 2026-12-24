using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Reactifact.AspNetCore;

/// <summary>Query, annotation and compatibility API logic for the trace dashboard.</summary>
internal sealed class UiTraceService
{
    private readonly ITraceStore _store;
    private readonly ITraceQueryStore? _query;
    private readonly ITraceReviewStore? _review;
    private readonly IReadOnlyList<TraceColumn> _columns;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _tagColors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _annotations =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _deleted = new(StringComparer.Ordinal);

    public UiTraceService(ITraceStore store, IReadOnlyList<TraceColumn>? columns = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _query = store as ITraceQueryStore;
        _review = store as ITraceReviewStore;
        _columns = columns ?? [];
    }

    private static string? OwnerTagPrefix()
    {
        var owner = TraceAccessScope.OwnerId;
        if (string.IsNullOrWhiteSpace(owner))
        {
            return null;
        }
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(owner))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"__owner:{token}::";
    }

    private static string ScopedTag(string tag) => OwnerTagPrefix() is { } prefix ? prefix + tag : tag;

    private static string? DisplayTag(string stored)
    {
        var prefix = OwnerTagPrefix();
        if (prefix is null)
        {
            return stored;
        }
        return stored.StartsWith(prefix, StringComparison.Ordinal) ? stored[prefix.Length..] : null;
    }

    public IReadOnlyList<RunTrace> AllTraces()
    {
        var byId = new Dictionary<string, RunTrace>(StringComparer.Ordinal);
        IEnumerable<RunTrace> source;
        if (_query is not null && TraceAccessScope.OwnerId is { } owner)
        {
            source = _query.Query(new TraceQuery
            {
                OwnerId = owner,
                IncludeUnowned = true,
                Limit = int.MaxValue,
                NewestFirst = false,
            }).Items;
        }
        else
        {
            source = _store.List();
        }
        foreach (var trace in source)
        {
            if (!_deleted.Contains(trace.Id) && TraceAccessScope.CanSee(trace))
            {
                byId[trace.Id] = trace;
            }
        }
        return byId.Values.ToArray();
    }

    public RunTrace? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || _deleted.Contains(id))
        {
            return null;
        }
        var trace = _store.Get(id);
        return trace is not null && TraceAccessScope.CanSee(trace) ? trace : null;
    }

    public IReadOnlyList<Dictionary<string, object?>> Annotations(string traceId)
    {
        if (_review is not null)
        {
            return _review.Annotations(traceId).Select(item => (Item: item, Tag: DisplayTag(item.Tag)))
                .Where(pair => pair.Tag is not null)
                .Select(pair => new Dictionary<string, object?>
                {
                    ["tag"] = pair.Tag,
                    ["note"] = pair.Item.Note,
                    ["color"] = pair.Item.Color,
                    ["created_at"] = pair.Item.CreatedAt,
                    ["updated_at"] = pair.Item.UpdatedAt,
                }).ToArray();
        }
        lock (_gate)
        {
            if (!_annotations.TryGetValue(traceId, out var list))
            {
                return [];
            }
            var result = new List<Dictionary<string, object?>>();
            foreach (var item in list)
            {
                var tag = DisplayTag(UiTraceProjection.Text(item["tag"]));
                if (tag is null)
                {
                    continue;
                }
                var copy = new Dictionary<string, object?>(item) { ["tag"] = tag };
                result.Add(copy);
            }
            return result;
        }
    }

    public object ListTraces(IQueryCollection query)
    {
        var items = AllTraces().Where(trace => Matches(trace, query)).ToArray();
        var sort = query["sort"].FirstOrDefault() ?? "started_at";
        var order = query["order"].FirstOrDefault() ?? "desc";
        var limit = ClampInt(query["limit"], 25, 1, 200);
        var offset = Math.Max(0, ParseInt(query["offset"], 0));
        var ordered = SortTraces(items, sort, order).ToArray();
        var allTraces = AllTraces();
        var page = ordered.Skip(offset).Take(limit)
            .Select(trace =>
            {
                var summary = UiTraceProjection.Summary(trace, Annotations(trace.Id));
                summary["fields"] = UiTraceColumns.Extract(_columns, trace, allTraces);
                return summary;
            })
            .ToArray();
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
            ["items"] = page,
            ["total"] = ordered.Length,
            ["stats"] = stats,
        };
    }

    public Dictionary<string, object?>? GetTrace(string id, int? spanLimit, int spanOffset)
    {
        var trace = Find(id);
        if (trace is null)
        {
            return null;
        }
        var data = UiTraceProjection.Trace(trace, Annotations(id), spanLimit, spanOffset);
        data["fields"] = UiTraceColumns.Extract(_columns, trace, AllTraces());
        return data;
    }

    public IEnumerable<RunTrace> MatchingTraces(IQueryCollection query)
    {
        var items = AllTraces().Where(trace => Matches(trace, query));
        var sort = query["sort"].FirstOrDefault() ?? "started_at";
        var order = query["order"].FirstOrDefault() ?? "desc";
        return SortTraces(items, sort, order);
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

    public object ListTags()
    {
        if (_review is not null)
        {
            var visibleIds = AllTraces().Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in visibleIds)
            {
                foreach (var annotation in _review.Annotations(id))
                {
                    var display = DisplayTag(annotation.Tag);
                    if (display is not null)
                    {
                        counts[display] = counts.TryGetValue(display, out var count) ? count + 1 : 1;
                    }
                }
            }
            var reviewed = _review.ListTags()
                .Select(item => (Item: item, Display: DisplayTag(item.Name)))
                .Where(pair => pair.Display is not null && counts.ContainsKey(pair.Display))
                .Select(pair => new Dictionary<string, object?>
                {
                    ["name"] = pair.Display,
                    ["color"] = pair.Item.Color,
                    ["count"] = counts[pair.Display!],
                    ["created_at"] = pair.Item.CreatedAt,
                }).ToArray();
            return new Dictionary<string, object?>
            {
                ["items"] = reviewed,
                ["total"] = reviewed.Length,
            };
        }
        var items = TagVocabulary();
        return new Dictionary<string, object?>
        {
            ["items"] = items,
            ["total"] = items.Count,
        };
    }

    public IReadOnlyList<Dictionary<string, object?>> TagVocabulary()
    {
        lock (_gate)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var colors = new Dictionary<string, string>(StringComparer.Ordinal);
            var visible = AllTraces().Select(trace => trace.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var pair in _tagColors)
            {
                if (DisplayTag(pair.Key) is { } display)
                {
                    colors[display] = pair.Value;
                }
            }
            foreach (var pair in _annotations)
            {
                if (_deleted.Contains(pair.Key) || !visible.Contains(pair.Key))
                {
                    continue;
                }
                foreach (var annotation in pair.Value)
                {
                    var name = DisplayTag(UiTraceProjection.Text(annotation["tag"]));
                    if (name is not null)
                    {
                        counts[name] = counts.TryGetValue(name, out var count) ? count + 1 : 1;
                    }
                }
            }
            var names = colors.Keys.Concat(counts.Keys).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal);
            return names.Select(name => new Dictionary<string, object?>
            {
                ["name"] = name,
                ["color"] = colors.TryGetValue(name, out var color) ? color : "",
                ["count"] = counts.TryGetValue(name, out var count) ? count : 0,
            }).ToArray();
        }
    }

    public int TagRuns(IEnumerable<string> ids, string tag, string note = "", string color = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        var traceIds = ids.Where(id => Find(id) is not null).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return _review.TagRuns(traceIds, scopedTag, note, color);
        }
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(color) || !_tagColors.ContainsKey(scopedTag))
            {
                _tagColors[scopedTag] = color;
            }
            var effectiveColor = _tagColors[scopedTag];
            var now = DateTimeOffset.UtcNow;
            foreach (var traceId in traceIds)
            {
                if (!_annotations.TryGetValue(traceId, out var list))
                {
                    list = [];
                    _annotations[traceId] = list;
                }
                var existing = list.FirstOrDefault(item =>
                    string.Equals(item["tag"]?.ToString(), scopedTag, StringComparison.Ordinal));
                if (existing is null)
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["tag"] = scopedTag,
                        ["note"] = note,
                        ["color"] = effectiveColor,
                        ["created_at"] = now,
                        ["updated_at"] = now,
                    });
                }
                else
                {
                    existing["note"] = note;
                    existing["color"] = effectiveColor;
                    existing["updated_at"] = now;
                }
            }
            return traceIds.Length;
        }
    }

    public int UntagRuns(IEnumerable<string> ids, string tag)
    {
        var traceIds = ids.Where(id => Find(id) is not null).Distinct(StringComparer.Ordinal).ToArray();
        var scopedTag = ScopedTag(tag);
        if (_review is not null)
        {
            return _review.UntagRuns(traceIds, scopedTag);
        }
        lock (_gate)
        {
            var removed = 0;
            foreach (var traceId in traceIds)
            {
                if (_annotations.TryGetValue(traceId, out var list))
                {
                    removed += list.RemoveAll(item =>
                        string.Equals(item["tag"]?.ToString(), scopedTag, StringComparison.Ordinal));
                }
            }
            return removed;
        }
    }

    public bool SetTagColor(string name, string color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            _review.SetTagColor(scopedName, color);
            return true;
        }
        lock (_gate)
        {
            _tagColors[scopedName] = color;
            foreach (var list in _annotations.Values)
            {
                foreach (var item in list.Where(item =>
                             string.Equals(item["tag"]?.ToString(), scopedName, StringComparison.Ordinal)))
                {
                    item["color"] = color;
                }
            }
            return true;
        }
    }

    public bool RenameTag(string oldName, string newName, string? color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        var scopedOld = ScopedTag(oldName);
        var scopedNew = ScopedTag(newName);
        if (_review is not null)
        {
            _review.RenameTag(scopedOld, scopedNew, color);
            return true;
        }
        lock (_gate)
        {
            if (_tagColors.TryGetValue(scopedOld, out var oldColor) || color is not null)
            {
                _tagColors.Remove(scopedOld);
                _tagColors[scopedNew] = color ?? oldColor ?? "";
            }
            foreach (var list in _annotations.Values)
            {
                foreach (var item in list.Where(item =>
                             string.Equals(item["tag"]?.ToString(), scopedOld, StringComparison.Ordinal)))
                {
                    item["tag"] = scopedNew;
                    if (color is not null)
                    {
                        item["color"] = color;
                    }
                    item["updated_at"] = DateTimeOffset.UtcNow;
                }
            }
            return true;
        }
    }

    public bool DeleteTag(string name)
    {
        var scopedName = ScopedTag(name);
        if (_review is not null)
        {
            _review.DeleteTag(scopedName);
            return true;
        }
        lock (_gate)
        {
            _tagColors.Remove(scopedName);
            foreach (var list in _annotations.Values)
            {
                list.RemoveAll(item =>
                    string.Equals(item["tag"]?.ToString(), scopedName, StringComparison.Ordinal));
            }
            return true;
        }
    }

    public bool DeleteTrace(string id)
    {
        if (Find(id) is null)
        {
            return false;
        }
        lock (_gate)
        {
            _deleted.Add(id);
        }
        return true;
    }

    public int DeleteSession(string sessionId)
    {
        var ids = AllTraces().Where(trace =>
            string.Equals(trace.SessionId, sessionId, StringComparison.Ordinal)).Select(trace => trace.Id).ToArray();
        lock (_gate)
        {
            foreach (var id in ids)
            {
                _deleted.Add(id);
            }
        }
        return ids.Length;
    }

    public object Sessions(IQueryCollection query)
    {
        var scope = query["scope"].FirstOrDefault();
        var q = query["q"].FirstOrDefault();
        var limit = ClampInt(query["limit"], 50, 1, 200);
        var offset = Math.Max(0, ParseInt(query["offset"], 0));
        var groups = AllTraces()
            .Where(trace => string.IsNullOrEmpty(scope) || string.Equals(trace.Scope, scope, StringComparison.Ordinal))
            .Where(trace => !string.IsNullOrEmpty(trace.SessionId))
            .Where(trace => string.IsNullOrWhiteSpace(q) ||
                            trace.SessionId.Contains(q, StringComparison.OrdinalIgnoreCase))
            .GroupBy(trace => trace.SessionId, StringComparer.Ordinal)
            .Select(group =>
            {
                var runs = group.ToArray();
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

    public object? Timeline(string sessionId)
    {
        var traces = AllTraces()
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

    public object? Hitl(IQueryCollection query)
    {
        var scope = query["scope"].FirstOrDefault();
        var all = AllTraces()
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

    public object ArtifactRuns(string artifactId, string? scope, int limit, int offset)
    {
        var hits = new List<Dictionary<string, object?>>();
        foreach (var trace in AllTraces()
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

    public object? Compare(string leftId, string rightId)
    {
        var left = Find(leftId);
        var right = Find(rightId);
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

    public object? Children(string traceId, int limit, int offset)
    {
        if (Find(traceId) is null)
        {
            return null;
        }
        var items = AllTraces()
            .Where(trace => string.Equals(trace.ParentRunId, traceId, StringComparison.Ordinal))
            .OrderBy(trace => trace.StartedAt)
            .ToArray();
        return new Dictionary<string, object?>
        {
            ["items"] = items.Skip(offset).Take(limit)
                .Select(trace => UiTraceProjection.Summary(trace, Annotations(trace.Id))).ToArray(),
            ["total"] = items.Length,
        };
    }

    public object? Diagram(string traceId, bool sequence)
    {
        var trace = Find(traceId);
        if (trace is null)
        {
            return null;
        }
        const int spanLimit = 200;
        var spans = trace.Spans.Take(spanLimit).ToArray();
        var hasRelations = spans.Any(span => span.Relations.Count > 0);
        var sequenceSource = sequence ? SequenceMermaid(trace, spans) : "";
        return new Dictionary<string, object?>
        {
            ["mermaid"] = sequenceSource,
            ["provenance"] = ProvenanceMermaid(trace, spans),
            ["truncated"] = trace.Spans.Count > spanLimit,
            ["graph_truncated"] = false,
            ["has_relations"] = hasRelations,
            ["span_total"] = trace.Spans.Count,
            ["span_limit"] = spanLimit,
        };
    }

    private bool Matches(RunTrace trace, IQueryCollection query)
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
            var annotations = Annotations(trace.Id).Select(item => item["tag"]?.ToString() ?? "").ToHashSet();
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

    private sealed class QuestionState
    {
        public required string Id { get; init; }
        public int Version { get; set; }
        public string Question { get; set; } = "";
        public string Kind { get; set; } = "question";
        public object? Notes { get; set; }
        public bool Answered { get; set; }
        public object? ResolutionData { get; set; }
        public object? ResolutionSchema { get; set; }
        public DateTimeOffset? ResolvedAt { get; set; }
        public DateTimeOffset? AskedAt { get; set; }
        public string AskedRunId { get; set; } = "";
        public string AnsweredRunId { get; set; } = "";
        public string AskedAgent { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Scope { get; set; } = "";
        public string AnswerArtifactId { get; set; } = "";
    }

    private sealed class SessionState
    {
        public Dictionary<string, QuestionState> Questions { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> Answers { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> AnswerByQuestion { get; } = new(StringComparer.Ordinal);
    }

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
