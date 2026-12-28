using System.Text;

namespace Reactifact;

/// <summary>Python-parity Mermaid renderers for run traces (<c>reactifact.viz</c>).</summary>
public static class TraceMermaid
{
    /// <summary>Renders the sequence diagram of one run (agents over time, tools, LLM calls).</summary>
    public static string TraceToMermaid(RunTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var lines = new List<string> { "sequenceDiagram", "    participant RT as Runtime" };
        var pidOf = new Dictionary<string, string>(StringComparer.Ordinal) { ["__runtime__"] = "RT" };
        var spanLlmCalls = trace.Spans.ToDictionary(
            span => (span.Generation, span.Index),
            span => trace.LlmCalls.Where(call => Matches(call.Node, call.Generation, span)).ToArray());
        var spanTools = trace.Spans.ToDictionary(
            span => (span.Generation, span.Index),
            span => trace.ToolCalls.Where(call => Matches(call.Node, call.Generation, span)).ToArray());
        var hasLlm = spanLlmCalls.Values.Any(calls => calls.Length > 0);
        foreach (var span in trace.Spans)
        {
            if (!pidOf.ContainsKey(span.Node))
            {
                var pid = $"A{pidOf.Count}";
                pidOf[span.Node] = pid;
                lines.Add($"    participant {pid} as \"{Escape(span.Node)}\"");
            }
        }
        if (hasLlm)
        {
            lines.Add("    participant LL as \"LLM (recording)\"");
        }
        foreach (var span in trace.Spans)
        {
            var pid = pidOf[span.Node];
            var eventName = span.Trigger is null ? "" : Snake(span.Trigger.Type.ToString());
            var eventText = eventName.Length > 0 ? Escape(eventName) : "react";
            var eventType = ShortType(span.EventArtifactType ?? span.Trigger?.ArtifactType);
            if (!string.IsNullOrEmpty(eventType))
            {
                eventText += $" · {Escape(eventType)}";
            }
            lines.Add($"    RT->>{pid}: {eventText}");
            lines.Add($"    activate {pid}");
            if (spanLlmCalls.TryGetValue((span.Generation, span.Index), out var llmCalls))
            {
                foreach (var call in llmCalls)
                {
                    var model = !string.IsNullOrEmpty(call.Model)
                        ? call.Model
                        : !string.IsNullOrEmpty(call.Provider) ? call.Provider : "llm";
                    var stat = $"{call.PromptTokens ?? 0} in → {call.CompletionTokens ?? 0} out · {call.DurationMs:F0} ms";
                    var message = $"{Escape(model)} · {stat}";
                    if (!string.IsNullOrEmpty(call.Error))
                    {
                        message += $" · ⚠ {Escape(call.Error)}";
                    }
                    lines.Add($"    {pid}->>LL: {message}");
                }
            }
            if (spanTools.TryGetValue((span.Generation, span.Index), out var tools))
            {
                foreach (var tool in tools)
                {
                    var message = $"{tool.Name} · {tool.DurationMs:F0} ms";
                    if (!tool.Succeeded)
                    {
                        message += $" · ⚠ {Escape(string.IsNullOrEmpty(tool.Error) ? "failed" : tool.Error)}";
                    }
                    lines.Add($"    {pid}->>{pid}: tool {Escape(message)}");
                }
            }
            var result = new List<string>
            {
                Plural(span.WriteRefs.Count > 0 ? span.WriteRefs.Count : span.Writes.Count, "write"),
                Plural(span.Reads.Count, "read"),
                $"{span.DurationMs:F0} ms",
            };
            if (!string.IsNullOrEmpty(span.Error))
            {
                result.Add($"⚠ {Escape(span.Error)}");
            }
            lines.Add($"    {pid}-->>RT: {string.Join(" · ", result)}");
            lines.Add($"    deactivate {pid}");
        }
        lines.Add($"    Note over RT: outcome={Escape(Snake(trace.Outcome.ToString()))} · duration={trace.DurationMs:F0} ms");
        return string.Join("\n", lines);
    }

    /// <summary>Renders only the provenance graph source for a trace.</summary>
    public static string TraceProvenanceToMermaid(
        RunTrace trace,
        int? maxNodes = null,
        int? maxEdges = null,
        bool includeInternal = false) =>
        TraceProvenanceGraph(trace, maxNodes, maxEdges, clickable: false, includeInternal).Source;

    /// <summary>
    /// Builds the provenance evidence graph: written artifacts become nodes and
    /// span relations become edges (Python <c>trace_provenance_graph</c> parity).
    /// </summary>
    public static (string Source, bool Truncated) TraceProvenanceGraph(
        RunTrace trace,
        int? maxNodes = null,
        int? maxEdges = null,
        bool clickable = false,
        bool includeInternal = false)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var selected = new Dictionary<string, (string Type, string Id)>(StringComparer.Ordinal);
        var selectedOrder = new List<string>();
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        var truncated = false;

        void AddNode(string artifactId, string dataType)
        {
            if (string.IsNullOrEmpty(artifactId))
            {
                return;
            }
            var shortType = ShortType(dataType);
            if (!includeInternal && (shortType == "Deletion" || artifactId.StartsWith("deleted:", StringComparison.Ordinal)))
            {
                return;
            }
            if (selected.TryGetValue(artifactId, out var current))
            {
                if (dataType.Length > 0 && (current.Type.Length == 0 || current.Type == "artifact"))
                {
                    selected[artifactId] = (dataType, artifactId);
                }
                return;
            }
            if (maxNodes is not null && selected.Count >= maxNodes.Value)
            {
                truncated = true;
                return;
            }
            selected[artifactId] = (dataType, artifactId);
            selectedOrder.Add(artifactId);
        }

        foreach (var span in trace.Spans)
        {
            if (span.WriteRefs.Count > 0)
            {
                foreach (var write in span.WriteRefs)
                {
                    AddNode(write.Id, ShortType(write.Type));
                    if (write.OpType == "delete")
                    {
                        deleted.Add(write.Id);
                    }
                }
            }
            else
            {
                foreach (var id in span.Writes)
                {
                    AddNode(id, "artifact");
                }
            }
            foreach (var relation in span.Relations)
            {
                AddNode(relation.SourceId, string.IsNullOrEmpty(relation.SourceType) ? "artifact" : ShortType(relation.SourceType));
                AddNode(relation.TargetId, string.IsNullOrEmpty(relation.TargetType) ? "artifact" : ShortType(relation.TargetType));
            }
        }
        if (selected.Count == 0)
        {
            return ("flowchart TD\n    EMPTY[\"no provenance recorded\"]", truncated);
        }
        var lines = new List<string> { "flowchart TD" };
        var nodeIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var artifactId in selectedOrder)
        {
            var node = $"N{index++}";
            nodeIds[artifactId] = node;
            var value = selected[artifactId];
            var label = $"{ShortType(value.Type)}:{ShortId(value.Id)}";
            if (deleted.Contains(artifactId))
            {
                label = "deleted " + label;
            }
            lines.Add($"    {node}[\"{Escape(label)}\"]");
            if (clickable)
            {
                lines.Add($"    click {node} href \"#artifact-{Uri.EscapeDataString(artifactId)}\"");
            }
        }
        var edges = 0;
        foreach (var span in trace.Spans)
        {
            foreach (var relation in span.Relations)
            {
                if (!nodeIds.TryGetValue(relation.SourceId, out var source) ||
                    !nodeIds.TryGetValue(relation.TargetId, out var target))
                {
                    continue;
                }
                if (maxEdges is not null && edges >= maxEdges.Value)
                {
                    truncated = true;
                    break;
                }
                lines.Add($"    {source} -->|\"{Escape(relation.Relation)}\"| {target}");
                edges++;
            }
            if (maxEdges is not null && edges >= maxEdges.Value)
            {
                break;
            }
        }
        if (deleted.Count > 0)
        {
            lines.Add("    classDef deleted stroke-dasharray: 4 2,color:#8b949e");
            var ids = string.Join(",", selectedOrder.Where(deleted.Contains).Select(id => nodeIds[id]));
            if (ids.Length > 0)
            {
                lines.Add($"    class {ids} deleted");
            }
        }
        return (string.Join("\n", lines), truncated);
    }

    private static bool Matches(string? node, int? generation, NodeSpan span) =>
        string.Equals(node, span.Node, StringComparison.Ordinal) &&
        (generation is null || generation == span.Generation);

    private static string Plural(int count, string word) =>
        $"{count} {word}{(count == 1 ? "" : "s")}";

    private static string Escape(string? text) =>
        (text ?? "").Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\"", "'", StringComparison.Ordinal)
            .Trim();

    private static string ShortType(string? dataType)
    {
        if (string.IsNullOrEmpty(dataType))
        {
            return "artifact";
        }
        var lastDot = dataType.LastIndexOf('.');
        return lastDot >= 0 ? dataType[(lastDot + 1)..] : dataType;
    }

    private static string ShortId(string value)
    {
        var separator = value.LastIndexOf(':');
        if (separator >= 0)
        {
            var tail = value[(separator + 1)..];
            return tail.Length > 8 ? $"{value[..separator]}:{tail[^8..]}" : value;
        }
        return value.Length <= 12 ? value : "…" + value[^8..];
    }

    private static string Snake(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }
        var builder = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            if (char.IsUpper(character))
            {
                if (i > 0)
                {
                    builder.Append('_');
                }
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                builder.Append(character);
            }
        }
        return builder.ToString();
    }
}
